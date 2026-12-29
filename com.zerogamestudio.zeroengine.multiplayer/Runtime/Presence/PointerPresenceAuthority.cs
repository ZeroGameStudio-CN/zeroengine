using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Presence
{
    public enum PointerIngressResult : byte
    {
        Accepted = 0,
        Disabled = 1,
        InvalidSeatOrOccupancy = 2,
        ConnectionMismatch = 3,
        StaleGateGeneration = 4,
        InvalidPayload = 5,
        RateLimited = 6,
        StaleSequence = 7
    }

    /// <summary>
    /// Server-authoritative pointer presence state machine supporting both ListenHost and
    /// DedicatedServer (localSeatIndex = -1). Enforces per-seat MessageSequenceGate ingress
    /// filtering before LatestPoseSlot[32] overwrites, per-seat token-bucket rate limiting,
    /// global GateGeneration invalidation, and MTU-safe (&lt;= 1024B) round-robin batched pose pumping.
    /// </summary>
    public sealed class PointerPresenceAuthority
    {
        private sealed class SeatSlot
        {
            public readonly MessageSequenceGate IngressPoseGate = new MessageSequenceGate();
            public readonly MessageSequenceGate IngressActionGate = new MessageSequenceGate();
            public readonly TokenBucketRateLimiter PoseRateLimiter = new TokenBucketRateLimiter(30d, 15d);
            public readonly TokenBucketRateLimiter ActionRateLimiter = new TokenBucketRateLimiter(8d, 6d);
            public readonly TokenBucketRateLimiter StyleRateLimiter = new TokenBucketRateLimiter(4d, 4d);

            public bool IsBound;
            public byte SeatIndex;
            public ulong OccupancyGeneration;
            public PlatformUserId UserId;
            public int ConnectionId = -1;
            public bool HasPose;
            public bool IsDirty;
            public bool IsHidden;
            public bool HasEffectivePoseSequence;
            public uint EffectivePoseSequence;
            public PointerPoseSample LatestPose;
            public uint StyleVersion;
            public string StyleKey = string.Empty;
            public bool HasPumpedOnce;
            public double LastPumpedElapsedSeconds;

            public void Reset()
            {
                IngressPoseGate.Reset();
                IngressActionGate.Reset();
                PoseRateLimiter.Reset();
                ActionRateLimiter.Reset();
                StyleRateLimiter.Reset();

                IsBound = false;
                OccupancyGeneration = 0ul;
                UserId = default(PlatformUserId);
                ConnectionId = -1;
                HasPose = false;
                IsDirty = false;
                IsHidden = false;
                HasEffectivePoseSequence = false;
                EffectivePoseSequence = PointerPresenceConstants.InvalidSequence;
                LatestPose = default(PointerPoseSample);
                StyleVersion = 0u;
                StyleKey = string.Empty;
                HasPumpedOnce = false;
                LastPumpedElapsedSeconds = 0d;
            }
        }

        private readonly SeatSlot[] _slots = new SeatSlot[PointerPresenceConstants.MaxSeats];
        private readonly PointerPresenceBudgetConfig _budgetConfig;
        private readonly PresenceDiagnostics _diagnostics;
        private readonly List<PointerPoseSample> _scratchBatch = new List<PointerPoseSample>(PointerPresenceConstants.MaxSeats);

        private SessionId _sessionId;
        private uint _stateEpoch;
        private SessionTopology _topology;
        private int _localSeatIndex = PointerPresenceConstants.DedicatedServerLocalSeatIndex;
        private bool _isEnabled = true;
        private uint _gateGeneration = 1u;
        private PointerWorldBounds _worldBounds;
        private int _activeSeatCount;
        private int _roundRobinCursor;
        private double _elapsedSeconds;
        private double _egressByteBudget;

        public PointerPresenceAuthority(
            PointerPresenceBudgetConfig budgetConfig = null,
            PresenceDiagnostics diagnostics = null)
        {
            _budgetConfig = budgetConfig ?? PointerPresenceBudgetConfig.Default;
            _diagnostics = diagnostics ?? new PresenceDiagnostics();

            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new SeatSlot { SeatIndex = (byte)i };
                _slots[i].ActionRateLimiter.Configure(_budgetConfig.ActionRatePerSecond, _budgetConfig.ActionBurstTokens);
                _slots[i].StyleRateLimiter.Configure(_budgetConfig.StyleRatePerSecond, _budgetConfig.StyleBurstTokens);
            }
        }

        public SessionId SessionId => _sessionId;
        public uint StateEpoch => _stateEpoch;
        public SessionTopology Topology => _topology;
        public int LocalSeatIndex => _localSeatIndex;
        public bool IsDedicatedServer => _topology == SessionTopology.DedicatedServer || _localSeatIndex < 0;
        public bool IsEnabled => _isEnabled;
        public uint GateGeneration => _gateGeneration;
        public PointerWorldBounds WorldBounds => _worldBounds;
        public int ActiveSeatCount => _activeSeatCount;
        public PointerPresenceBudgetConfig BudgetConfig => _budgetConfig;
        public PresenceDiagnostics Diagnostics => _diagnostics;
        public PointerPresenceTierBudget CurrentTierBudget => _budgetConfig.Evaluate(_activeSeatCount);

        public void ConfigureSession(
            SessionId sessionId,
            uint stateEpoch,
            SessionTopology topology = SessionTopology.ListenHost,
            int localSeatIndex = PointerPresenceConstants.DedicatedServerLocalSeatIndex,
            bool startEnabled = true)
        {
            _sessionId = sessionId;
            _stateEpoch = stateEpoch == 0u ? 1u : stateEpoch;
            _topology = topology;
            _localSeatIndex = topology == SessionTopology.DedicatedServer
                ? PointerPresenceConstants.DedicatedServerLocalSeatIndex
                : (localSeatIndex >= 0 && localSeatIndex < PointerPresenceConstants.MaxSeats
                    ? localSeatIndex
                    : PointerPresenceConstants.DedicatedServerLocalSeatIndex);
            _isEnabled = startEnabled;
            _gateGeneration = PointerPresenceConstants.NextSequence(_gateGeneration);
            _roundRobinCursor = 0;
            _elapsedSeconds = 0d;
            _egressByteBudget = 0d;

            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].Reset();
            }

            _activeSeatCount = 0;
            _diagnostics.SetActivePointerSeats(0);
        }

        public bool SetWorldBounds(PointerWorldBounds bounds, PointerCoordinateSpace requiredSpace = PointerCoordinateSpace.World2D)
        {
            if (!bounds.IsValidFor(requiredSpace))
            {
                return false;
            }

            _worldBounds = bounds;
            return true;
        }

        /// <summary>
        /// Toggles the global pointer presence gate. Every state transition monotonically increments
        /// GateGeneration so in-flight unreliable poses from prior phases are dropped unconditionally.
        /// </summary>
        public uint SetEnabled(bool enabled)
        {
            if (_isEnabled == enabled)
            {
                return _gateGeneration;
            }

            _isEnabled = enabled;
            _gateGeneration = PointerPresenceConstants.NextSequence(_gateGeneration);

            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].IsDirty = false;
                if (!enabled)
                {
                    _slots[i].IsHidden = true;
                }
            }

            return _gateGeneration;
        }

        /// <summary>
        /// Explicitly bumps GateGeneration (e.g. phase transition) without changing IsEnabled.
        /// </summary>
        public uint BumpGateGeneration()
        {
            _gateGeneration = PointerPresenceConstants.NextSequence(_gateGeneration);
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].IsDirty = false;
            }

            return _gateGeneration;
        }

        public bool OnSeatBound(
            int seatIndex,
            ulong occupancyGeneration,
            PlatformUserId userId = default(PlatformUserId),
            int connectionId = -1)
        {
            if (seatIndex < 0 || seatIndex >= _slots.Length || occupancyGeneration == 0ul)
            {
                return false;
            }

            SeatSlot slot = _slots[seatIndex];
            bool wasBound = slot.IsBound;
            slot.Reset();
            slot.IsBound = true;
            slot.SeatIndex = (byte)seatIndex;
            slot.OccupancyGeneration = occupancyGeneration;
            slot.UserId = userId;
            slot.ConnectionId = connectionId;

            if (!wasBound)
            {
                _activeSeatCount++;
                _diagnostics.SetActivePointerSeats(_activeSeatCount);
                RefreshRateLimitTiers();
            }
            else
            {
                PointerPresenceTierBudget tier = CurrentTierBudget;
                slot.PoseRateLimiter.Configure(tier.IngressRatePerSecond, tier.IngressBurstTokens);
            }

            return true;
        }

        public bool OnSeatRevoked(int seatIndex, ulong expectedOccupancyGeneration = 0ul)
        {
            if (seatIndex < 0 || seatIndex >= _slots.Length)
            {
                return false;
            }

            SeatSlot slot = _slots[seatIndex];
            if (!slot.IsBound)
            {
                return false;
            }

            if (expectedOccupancyGeneration != 0ul && slot.OccupancyGeneration != expectedOccupancyGeneration)
            {
                return false;
            }

            slot.Reset();
            if (_activeSeatCount > 0)
            {
                _activeSeatCount--;
            }

            _diagnostics.SetActivePointerSeats(_activeSeatCount);
            RefreshRateLimitTiers();
            return true;
        }

        public bool ShouldRelayToSeat(int originSeatIndex, int targetSeatIndex)
        {
            if (targetSeatIndex < 0 || targetSeatIndex >= _slots.Length)
            {
                return false;
            }

            if (!_slots[targetSeatIndex].IsBound)
            {
                return false;
            }

            // Exclude origin seat to guarantee ListenHost single-delivery (no duplicate loopback).
            return originSeatIndex != targetSeatIndex;
        }

        public PointerIngressResult SubmitClientPoseFromConnection(
            int connectionId,
            in PointerPoseSample sample,
            double nowSeconds,
            out PointerPoseSample authoritativeSample)
        {
            authoritativeSample = default(PointerPoseSample);
            if (sample.SeatIndex >= _slots.Length)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidSeatOrOccupancy;
            }

            SeatSlot slot = _slots[sample.SeatIndex];
            if (!slot.IsBound || slot.OccupancyGeneration != sample.OccupancyGeneration)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidSeatOrOccupancy;
            }

            if (slot.ConnectionId >= 0 && slot.ConnectionId != connectionId)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.ConnectionMismatch;
            }

            return SubmitClientPose(in sample, nowSeconds, out authoritativeSample);
        }

        public PointerIngressResult SubmitClientPoseCoordinates(
            uint sequence,
            byte seatIndex,
            ulong occupancyGeneration,
            uint gateGeneration,
            PointerCoordinateSpace coordinateSpace,
            PointerInputSourceKind inputSource,
            float x,
            float y,
            float z,
            double nowSeconds,
            out PointerPoseSample authoritativeSample,
            uint semanticTargetId = 0u,
            uint mapVersion = 0u)
        {
            authoritativeSample = default(PointerPoseSample);
            if (!PointerQuantizer.TryQuantizePosition(
                    coordinateSpace,
                    x,
                    y,
                    z,
                    in _worldBounds,
                    out ushort qx,
                    out ushort qy,
                    out ushort qz,
                    clamp: false))
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidPayload;
            }

            uint resolvedMapVersion = mapVersion != 0u
                ? mapVersion
                : (coordinateSpace == PointerCoordinateSpace.NormalizedContentRect ? 0u : _worldBounds.MapVersion);

            PointerPoseSample sample = new PointerPoseSample(
                sequence,
                seatIndex,
                occupancyGeneration,
                gateGeneration,
                coordinateSpace,
                inputSource,
                qx,
                qy,
                qz,
                semanticTargetId,
                resolvedMapVersion);

            return SubmitClientPose(in sample, nowSeconds, out authoritativeSample);
        }

        public PointerIngressResult SubmitClientPose(
            in PointerPoseSample sample,
            double nowSeconds,
            out PointerPoseSample authoritativeSample)
        {
            authoritativeSample = default(PointerPoseSample);

            if (!_isEnabled)
            {
                _diagnostics.RecordPointerStaleGateDrop();
                return PointerIngressResult.Disabled;
            }

            if (!sample.HasValidHeader)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidPayload;
            }

            SeatSlot slot = _slots[sample.SeatIndex];
            if (!slot.IsBound || slot.OccupancyGeneration != sample.OccupancyGeneration)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidSeatOrOccupancy;
            }

            if (sample.GateGeneration != _gateGeneration)
            {
                _diagnostics.RecordPointerStaleGateDrop();
                return PointerIngressResult.StaleGateGeneration;
            }

            if (sample.CoordinateSpace != PointerCoordinateSpace.NormalizedContentRect)
            {
                if (!_worldBounds.IsValidFor(sample.CoordinateSpace))
                {
                    _diagnostics.RecordPointerInvalidPayloadDrop();
                    return PointerIngressResult.InvalidPayload;
                }

                if (sample.MapVersion != 0u && _worldBounds.MapVersion != 0u && sample.MapVersion != _worldBounds.MapVersion)
                {
                    _diagnostics.RecordPointerInvalidPayloadDrop();
                    return PointerIngressResult.InvalidPayload;
                }
            }

            // Per-seat MessageSequenceGate check BEFORE mutating LatestPoseSlot[32] or burning tokens on stale UDP jitter.
            if (slot.IngressPoseGate.HasAcceptedSequence &&
                !MessageSequenceGate.IsNewer(sample.Sequence, slot.IngressPoseGate.LastAcceptedSequence))
            {
                _diagnostics.RecordPointerStaleSequenceDrop();
                return PointerIngressResult.StaleSequence;
            }

            if (!slot.PoseRateLimiter.TryConsume(nowSeconds, 1d))
            {
                _diagnostics.RecordPointerRateLimitDrop();
                return PointerIngressResult.RateLimited;
            }

            if (!slot.IngressPoseGate.TryAccept(sample.Sequence))
            {
                _diagnostics.RecordPointerStaleSequenceDrop();
                return PointerIngressResult.StaleSequence;
            }

            authoritativeSample = sample.WithGateGeneration(_gateGeneration);
            slot.HasPose = true;
            slot.IsHidden = false;
            slot.HasEffectivePoseSequence = true;
            slot.EffectivePoseSequence = authoritativeSample.Sequence;
            slot.LatestPose = authoritativeSample;
            slot.IsDirty = true;

            _diagnostics.RecordPointerPoseAccepted();
            return PointerIngressResult.Accepted;
        }

        public PointerIngressResult SubmitClientAction(
            in PointerActionEvent action,
            double nowSeconds,
            out PointerActionEvent authoritativeAction)
        {
            authoritativeAction = default(PointerActionEvent);

            if (!action.HasValidHeader)
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidPayload;
            }

            if (!_isEnabled && action.ActionKind != PointerActionKind.Hide)
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerStaleGateDrop();
                return PointerIngressResult.Disabled;
            }

            SeatSlot slot = _slots[action.SeatIndex];
            if (!slot.IsBound || slot.OccupancyGeneration != action.OccupancyGeneration)
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidSeatOrOccupancy;
            }

            if (action.ActionKind == PointerActionKind.Hide)
            {
                bool staleGate = action.GateGeneration != 0u &&
                                 _gateGeneration != 0u &&
                                 action.GateGeneration != _gateGeneration &&
                                 !MessageSequenceGate.IsNewer(action.GateGeneration, _gateGeneration);
                if (staleGate || (_isEnabled && action.GateGeneration != _gateGeneration))
                {
                    _diagnostics.RecordPointerActionDropped();
                    _diagnostics.RecordPointerStaleGateDrop();
                    return PointerIngressResult.StaleGateGeneration;
                }
            }
            else if (action.GateGeneration != _gateGeneration)
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerStaleGateDrop();
                return PointerIngressResult.StaleGateGeneration;
            }

            if (action.ActionKind != PointerActionKind.Hide &&
                action.CoordinateSpace != PointerCoordinateSpace.NormalizedContentRect)
            {
                if (!_worldBounds.IsValidFor(action.CoordinateSpace))
                {
                    _diagnostics.RecordPointerActionDropped();
                    _diagnostics.RecordPointerInvalidPayloadDrop();
                    return PointerIngressResult.InvalidPayload;
                }

                if (action.MapVersion != 0u && _worldBounds.MapVersion != 0u && action.MapVersion != _worldBounds.MapVersion)
                {
                    _diagnostics.RecordPointerActionDropped();
                    _diagnostics.RecordPointerInvalidPayloadDrop();
                    return PointerIngressResult.InvalidPayload;
                }
            }

            if (slot.IngressActionGate.HasAcceptedSequence &&
                !MessageSequenceGate.IsNewer(action.ActionSequence, slot.IngressActionGate.LastAcceptedSequence))
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerStaleSequenceDrop();
                return PointerIngressResult.StaleSequence;
            }

            if (!slot.ActionRateLimiter.TryConsume(nowSeconds, 1d))
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerRateLimitDrop();
                return PointerIngressResult.RateLimited;
            }

            if (!slot.IngressActionGate.TryAccept(action.ActionSequence))
            {
                _diagnostics.RecordPointerActionDropped();
                _diagnostics.RecordPointerStaleSequenceDrop();
                return PointerIngressResult.StaleSequence;
            }

            uint effectiveSeq = slot.EffectivePoseSequence;
            if (action.ActionKind == PointerActionKind.Hide)
            {
                bool hasStrictlyNewerPose =
                    action.EffectivePoseSequence != PointerPresenceConstants.InvalidSequence &&
                    slot.IngressPoseGate.HasAcceptedSequence &&
                    MessageSequenceGate.IsNewer(slot.IngressPoseGate.LastAcceptedSequence, action.EffectivePoseSequence);

                if (!hasStrictlyNewerPose)
                {
                    if (action.EffectivePoseSequence != PointerPresenceConstants.InvalidSequence)
                    {
                        if (!slot.IngressPoseGate.HasAcceptedSequence ||
                            MessageSequenceGate.IsNewer(action.EffectivePoseSequence, slot.IngressPoseGate.LastAcceptedSequence))
                        {
                            slot.IngressPoseGate.TryAccept(action.EffectivePoseSequence);
                            slot.HasEffectivePoseSequence = true;
                            slot.EffectivePoseSequence = action.EffectivePoseSequence;
                        }
                        else if (slot.IngressPoseGate.LastAcceptedSequence == action.EffectivePoseSequence)
                        {
                            slot.HasEffectivePoseSequence = true;
                            slot.EffectivePoseSequence = action.EffectivePoseSequence;
                        }
                    }

                    effectiveSeq = slot.EffectivePoseSequence;
                    slot.IsHidden = true;
                    slot.IsDirty = false;
                }
                else
                {
                    effectiveSeq = action.EffectivePoseSequence;
                }
            }

            authoritativeAction = action.WithEffectiveWatermark(_gateGeneration, effectiveSeq);
            _diagnostics.RecordPointerActionAccepted();
            return PointerIngressResult.Accepted;
        }

        public PointerIngressResult SubmitClientStyle(
            in PointerStyleUpdate style,
            double nowSeconds,
            out PointerStyleUpdate authoritativeStyle)
        {
            authoritativeStyle = default(PointerStyleUpdate);

            if (style.SeatIndex >= _slots.Length || style.OccupancyGeneration == 0ul)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidSeatOrOccupancy;
            }

            SeatSlot slot = _slots[style.SeatIndex];
            if (!slot.IsBound || slot.OccupancyGeneration != style.OccupancyGeneration)
            {
                _diagnostics.RecordPointerInvalidPayloadDrop();
                return PointerIngressResult.InvalidSeatOrOccupancy;
            }

            if (style.StyleVersion != 0u && style.StyleVersion <= slot.StyleVersion)
            {
                _diagnostics.RecordPointerStaleSequenceDrop();
                return PointerIngressResult.StaleSequence;
            }

            if (!slot.StyleRateLimiter.TryConsume(nowSeconds, 1d))
            {
                _diagnostics.RecordPointerRateLimitDrop();
                return PointerIngressResult.RateLimited;
            }

            string sanitizedKey = ChatTextSanitizer.SanitizeStyleKey(style.StyleKey, _budgetConfig.MaxStyleKeyLength);
            uint nextVersion = style.StyleVersion > slot.StyleVersion
                ? style.StyleVersion
                : unchecked(slot.StyleVersion + 1u);
            if (nextVersion == 0u)
            {
                nextVersion = 1u;
            }

            slot.StyleVersion = nextVersion;
            slot.StyleKey = sanitizedKey;

            authoritativeStyle = new PointerStyleUpdate(
                slot.SeatIndex,
                slot.OccupancyGeneration,
                slot.StyleVersion,
                slot.StyleKey);

            return PointerIngressResult.Accepted;
        }

        /// <summary>
        /// Packs dirty LatestPoseSlot[32] entries into MTU-safe (&lt;= 1024B) unreliable batches using a
        /// fair round-robin cursor, bounded by the active player-count tier budget.
        /// </summary>
        public PointerPumpResult PumpDirtyPoses(double deltaSeconds, Action<PointerPoseBatch> onBatchReady)
        {
            if (onBatchReady == null)
            {
                throw new ArgumentNullException(nameof(onBatchReady));
            }

            if (!_isEnabled || _activeSeatCount == 0 ||
                double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds) || deltaSeconds <= 0d)
            {
                return default(PointerPumpResult);
            }

            _elapsedSeconds += deltaSeconds;
            PointerPresenceTierBudget tier = CurrentTierBudget;

            int maxBatchBytes = Math.Min(tier.MaxBatchBytes, PointerPresenceConstants.MaxMtuBatchBytes);
            double maxBurstBytes = Math.Max(maxBatchBytes, tier.MaxRoomBytesPerSecond * 0.25d);
            _egressByteBudget = Math.Min(maxBurstBytes, _egressByteBudget + deltaSeconds * tier.MaxRoomBytesPerSecond);

            int minEntryBatchBytes = PointerPresenceConstants.PoseBatchHeaderBytes + PointerPresenceConstants.PoseWireEntryBytes;
            if (_egressByteBudget < minEntryBatchBytes)
            {
                return default(PointerPumpResult);
            }

            int batchesSent = 0;
            int totalPosesSent = 0;
            int totalBytesSent = 0;
            double minInterval = tier.MinSendIntervalSeconds;

            while (batchesSent < tier.MaxBatchesPerPump && _egressByteBudget >= minEntryBatchBytes)
            {
                _scratchBatch.Clear();
                int batchBytes = PointerPresenceConstants.PoseBatchHeaderBytes;
                int inspected = 0;

                while (inspected < _slots.Length)
                {
                    int idx = _roundRobinCursor;
                    SeatSlot slot = _slots[idx];

                    if (slot.IsBound && slot.IsDirty && slot.HasPose && !slot.IsHidden)
                    {
                        bool intervalElapsed = !slot.HasPumpedOnce ||
                                               (_elapsedSeconds - slot.LastPumpedElapsedSeconds) + 1e-6 >= minInterval;
                        if (intervalElapsed)
                        {
                            int candidateBytes = batchBytes + PointerPresenceConstants.PoseWireEntryBytes;
                            if (candidateBytes > maxBatchBytes || candidateBytes > _egressByteBudget)
                            {
                                // Leave cursor on this eligible seat so next batch/tick serves it first.
                                break;
                            }

                            _scratchBatch.Add(slot.LatestPose);
                            batchBytes = candidateBytes;
                            slot.IsDirty = false;
                            slot.HasPumpedOnce = true;
                            slot.LastPumpedElapsedSeconds = _elapsedSeconds;
                        }
                    }

                    _roundRobinCursor = (_roundRobinCursor + 1) % _slots.Length;
                    inspected++;
                }

                if (_scratchBatch.Count == 0)
                {
                    break;
                }

                _egressByteBudget = Math.Max(0d, _egressByteBudget - batchBytes);
                PointerPoseSample[] payload = _scratchBatch.ToArray();
                PointerPoseBatch batch = new PointerPoseBatch(
                    _sessionId,
                    _stateEpoch,
                    _gateGeneration,
                    batchBytes,
                    payload);

                onBatchReady(batch);
                _diagnostics.RecordPointerPumpBatch(payload.Length, batchBytes);

                batchesSent++;
                totalPosesSent += payload.Length;
                totalBytesSent += batchBytes;
            }

            return new PointerPumpResult(batchesSent, totalPosesSent, totalBytesSent);
        }

        public PointerBaselineSnapshot BuildBaselineSnapshot()
        {
            List<PointerBaselineEntry> entries = new List<PointerBaselineEntry>(_activeSeatCount);
            for (int i = 0; i < _slots.Length; i++)
            {
                SeatSlot slot = _slots[i];
                if (!slot.IsBound)
                {
                    continue;
                }

                entries.Add(new PointerBaselineEntry(
                    slot.SeatIndex,
                    slot.OccupancyGeneration,
                    _gateGeneration,
                    slot.EffectivePoseSequence,
                    slot.IsHidden || !_isEnabled,
                    slot.HasPose,
                    slot.LatestPose,
                    slot.StyleVersion,
                    slot.StyleKey));
            }

            return new PointerBaselineSnapshot(
                _sessionId,
                _stateEpoch,
                _isEnabled,
                _gateGeneration,
                _worldBounds,
                entries);
        }

        public bool TryGetSeatState(int seatIndex, out PointerBaselineEntry entry)
        {
            entry = default(PointerBaselineEntry);
            if (seatIndex < 0 || seatIndex >= _slots.Length || !_slots[seatIndex].IsBound)
            {
                return false;
            }

            SeatSlot slot = _slots[seatIndex];
            entry = new PointerBaselineEntry(
                slot.SeatIndex,
                slot.OccupancyGeneration,
                _gateGeneration,
                slot.EffectivePoseSequence,
                slot.IsHidden || !_isEnabled,
                slot.HasPose,
                slot.LatestPose,
                slot.StyleVersion,
                slot.StyleKey);
            return true;
        }

        private void RefreshRateLimitTiers()
        {
            PointerPresenceTierBudget tier = CurrentTierBudget;
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].PoseRateLimiter.Configure(tier.IngressRatePerSecond, tier.IngressBurstTokens);
            }
        }
    }
}
