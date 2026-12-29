using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Presence
{
    public readonly struct PointerMirrorSmoothingConfig
    {
        public PointerMirrorSmoothingConfig(
            float lerpSpeed = 18f,
            float touchIdleFadeDelaySeconds = 1.25f,
            float touchIdleFadeDurationSeconds = 0.35f,
            float virtualCursorIdleFadeDelaySeconds = 2.5f,
            float virtualCursorIdleFadeDurationSeconds = 0.5f)
        {
            LerpSpeed = lerpSpeed > 0f && float.IsFinite(lerpSpeed) ? lerpSpeed : 18f;
            TouchIdleFadeDelaySeconds = touchIdleFadeDelaySeconds >= 0f && float.IsFinite(touchIdleFadeDelaySeconds)
                ? touchIdleFadeDelaySeconds
                : 1.25f;
            TouchIdleFadeDurationSeconds = touchIdleFadeDurationSeconds > 0f && float.IsFinite(touchIdleFadeDurationSeconds)
                ? touchIdleFadeDurationSeconds
                : 0.35f;
            VirtualCursorIdleFadeDelaySeconds = virtualCursorIdleFadeDelaySeconds >= 0f && float.IsFinite(virtualCursorIdleFadeDelaySeconds)
                ? virtualCursorIdleFadeDelaySeconds
                : 2.5f;
            VirtualCursorIdleFadeDurationSeconds = virtualCursorIdleFadeDurationSeconds > 0f && float.IsFinite(virtualCursorIdleFadeDurationSeconds)
                ? virtualCursorIdleFadeDurationSeconds
                : 0.5f;
        }

        public float LerpSpeed { get; }
        public float TouchIdleFadeDelaySeconds { get; }
        public float TouchIdleFadeDurationSeconds { get; }
        public float VirtualCursorIdleFadeDelaySeconds { get; }
        public float VirtualCursorIdleFadeDurationSeconds { get; }

        public static PointerMirrorSmoothingConfig Default => new PointerMirrorSmoothingConfig();
    }

    public readonly struct PointerMirrorSeatView
    {
        public PointerMirrorSeatView(
            byte seatIndex,
            ulong occupancyGeneration,
            bool isActive,
            bool isVisible,
            float alpha,
            PointerCoordinateSpace coordinateSpace,
            PointerInputSourceKind inputSource,
            float currentX,
            float currentY,
            float currentZ,
            float targetX,
            float targetY,
            float targetZ,
            uint lastPoseSequence,
            uint semanticTargetId,
            uint styleVersion,
            string styleKey)
        {
            SeatIndex = seatIndex;
            OccupancyGeneration = occupancyGeneration;
            IsActive = isActive;
            IsVisible = isVisible;
            Alpha = alpha;
            CoordinateSpace = coordinateSpace;
            InputSource = inputSource;
            CurrentX = currentX;
            CurrentY = currentY;
            CurrentZ = currentZ;
            TargetX = targetX;
            TargetY = targetY;
            TargetZ = targetZ;
            LastPoseSequence = lastPoseSequence;
            SemanticTargetId = semanticTargetId;
            StyleVersion = styleVersion;
            StyleKey = styleKey ?? string.Empty;
        }

        public byte SeatIndex { get; }
        public ulong OccupancyGeneration { get; }
        public bool IsActive { get; }
        public bool IsVisible { get; }
        public float Alpha { get; }
        public PointerCoordinateSpace CoordinateSpace { get; }
        public PointerInputSourceKind InputSource { get; }
        public float CurrentX { get; }
        public float CurrentY { get; }
        public float CurrentZ { get; }
        public float TargetX { get; }
        public float TargetY { get; }
        public float TargetZ { get; }
        public uint LastPoseSequence { get; }
        public uint SemanticTargetId { get; }
        public uint StyleVersion { get; }
        public string StyleKey { get; }
    }

    /// <summary>
    /// Client-side pointer presence mirror keyed by (SessionId, StateEpoch, SeatIndex, OccupancyGeneration).
    /// Enforces uint sequence wrap-around, cross-channel Hide/Pose/Baseline/GateGeneration watermark rules,
    /// first-frame snap on late-join/re-enable, adaptive distance-boost exponential smoothing, and idle
    /// fade-out for Touch and VirtualCursor sources.
    /// </summary>
    public sealed class PointerPresenceMirror
    {
        private sealed class MirrorSlot
        {
            public readonly MessageSequenceGate PoseGate = new MessageSequenceGate();
            public readonly MessageSequenceGate ActionGate = new MessageSequenceGate();

            public bool IsActive;
            public byte SeatIndex;
            public ulong OccupancyGeneration;
            public ulong MinAcceptedOccupancyGeneration;
            public bool IsVisible;
            public bool HasSnappedFirstFrame;
            public bool HiddenAtCurrentPoseSequence;
            public float Alpha;
            public PointerCoordinateSpace CoordinateSpace;
            public PointerInputSourceKind InputSource;
            public float CurrentX;
            public float CurrentY;
            public float CurrentZ;
            public float TargetX;
            public float TargetY;
            public float TargetZ;
            public uint SemanticTargetId;
            public uint StyleVersion;
            public string StyleKey = string.Empty;
            public double LastUpdateSeconds;

            public void ResetForNewOccupancy(ulong newOccGen)
            {
                PoseGate.Reset();
                ActionGate.Reset();
                IsActive = true;
                OccupancyGeneration = newOccGen;
                if (newOccGen > MinAcceptedOccupancyGeneration)
                {
                    MinAcceptedOccupancyGeneration = newOccGen;
                }

                IsVisible = false;
                HasSnappedFirstFrame = false;
                HiddenAtCurrentPoseSequence = false;
                Alpha = 0f;
                CoordinateSpace = PointerCoordinateSpace.NormalizedContentRect;
                InputSource = PointerInputSourceKind.Mouse;
                CurrentX = 0f;
                CurrentY = 0f;
                CurrentZ = 0f;
                TargetX = 0f;
                TargetY = 0f;
                TargetZ = 0f;
                SemanticTargetId = 0u;
                StyleVersion = 0u;
                StyleKey = string.Empty;
                LastUpdateSeconds = 0d;
            }

            public void Revoke(ulong revokedOccGen)
            {
                ulong floor = revokedOccGen > OccupancyGeneration ? revokedOccGen : OccupancyGeneration;
                if (floor < ulong.MaxValue)
                {
                    floor++;
                }

                if (floor > MinAcceptedOccupancyGeneration)
                {
                    MinAcceptedOccupancyGeneration = floor;
                }

                PoseGate.Reset();
                ActionGate.Reset();
                IsActive = false;
                OccupancyGeneration = 0ul;
                IsVisible = false;
                HasSnappedFirstFrame = false;
                HiddenAtCurrentPoseSequence = false;
                Alpha = 0f;
                StyleVersion = 0u;
                StyleKey = string.Empty;
            }

            public void HardReset()
            {
                PoseGate.Reset();
                ActionGate.Reset();
                IsActive = false;
                OccupancyGeneration = 0ul;
                MinAcceptedOccupancyGeneration = 0ul;
                IsVisible = false;
                HasSnappedFirstFrame = false;
                HiddenAtCurrentPoseSequence = false;
                Alpha = 0f;
                CoordinateSpace = PointerCoordinateSpace.NormalizedContentRect;
                InputSource = PointerInputSourceKind.Mouse;
                CurrentX = 0f;
                CurrentY = 0f;
                CurrentZ = 0f;
                TargetX = 0f;
                TargetY = 0f;
                TargetZ = 0f;
                SemanticTargetId = 0u;
                StyleVersion = 0u;
                StyleKey = string.Empty;
                LastUpdateSeconds = 0d;
            }

            public PointerMirrorSeatView ToView()
            {
                return new PointerMirrorSeatView(
                    SeatIndex,
                    OccupancyGeneration,
                    IsActive,
                    IsVisible,
                    Alpha,
                    CoordinateSpace,
                    InputSource,
                    CurrentX,
                    CurrentY,
                    CurrentZ,
                    TargetX,
                    TargetY,
                    TargetZ,
                    PoseGate.HasAcceptedSequence ? PoseGate.LastAcceptedSequence : 0u,
                    SemanticTargetId,
                    StyleVersion,
                    StyleKey);
            }
        }

        private readonly MirrorSlot[] _slots = new MirrorSlot[PointerPresenceConstants.MaxSeats];
        private readonly PointerMirrorSmoothingConfig _smoothingConfig;

        private SessionId _sessionId;
        private uint _stateEpoch;
        private int _localSeatIndex = PointerPresenceConstants.DedicatedServerLocalSeatIndex;
        private bool _isEnabled = true;
        private uint _gateGeneration;
        private PointerWorldBounds _worldBounds;

        public PointerPresenceMirror(PointerMirrorSmoothingConfig? smoothingConfig = null)
        {
            _smoothingConfig = smoothingConfig ?? PointerMirrorSmoothingConfig.Default;
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i] = new MirrorSlot { SeatIndex = (byte)i };
            }
        }

        public event Action<PointerActionEvent> ActionAccepted;
        public event Action<PointerStyleUpdate> StyleChanged;

        public SessionId SessionId => _sessionId;
        public uint StateEpoch => _stateEpoch;
        public int LocalSeatIndex => _localSeatIndex;
        public bool IsEnabled => _isEnabled;
        public uint GateGeneration => _gateGeneration;
        public PointerWorldBounds WorldBounds => _worldBounds;
        public PointerMirrorSmoothingConfig SmoothingConfig => _smoothingConfig;

        /// <summary>
        /// Adaptive distance-boost exponential smoothing factor:
        /// baseT = 1 - exp(-lerpSpeed * dt); t = clamp01(baseT + clamp01(dist * 2f) * 0.25f).
        /// </summary>
        public static float ComputeSmoothingFactor(float lerpSpeed, float deltaTime, float distance)
        {
            if (!float.IsFinite(lerpSpeed) || lerpSpeed <= 0f ||
                !float.IsFinite(deltaTime) || deltaTime <= 0f)
            {
                return 0f;
            }

            float safeDist = float.IsFinite(distance) && distance > 0f ? distance : 0f;
            float baseT = 1f - (float)Math.Exp(-lerpSpeed * deltaTime);
            float boost = Clamp01(safeDist * 2f) * 0.25f;
            return Clamp01(baseT + boost);
        }

        public bool BeginSession(
            SessionId sessionId,
            uint stateEpoch,
            int localSeatIndex = PointerPresenceConstants.DedicatedServerLocalSeatIndex,
            bool isEnabled = true,
            uint gateGeneration = 0u)
        {
            if (stateEpoch == 0u)
            {
                return false;
            }

            if (_sessionId == sessionId && _stateEpoch != 0u &&
                stateEpoch != _stateEpoch && !MessageSequenceGate.IsNewer(stateEpoch, _stateEpoch))
            {
                return false;
            }

            _sessionId = sessionId;
            _stateEpoch = stateEpoch;
            _localSeatIndex = localSeatIndex >= 0 && localSeatIndex < PointerPresenceConstants.MaxSeats
                ? localSeatIndex
                : PointerPresenceConstants.DedicatedServerLocalSeatIndex;
            _isEnabled = isEnabled;
            _gateGeneration = gateGeneration;
            _worldBounds = default(PointerWorldBounds);

            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].HardReset();
            }

            return true;
        }

        public void Clear()
        {
            _sessionId = default(SessionId);
            _stateEpoch = 0u;
            _localSeatIndex = PointerPresenceConstants.DedicatedServerLocalSeatIndex;
            _isEnabled = true;
            _gateGeneration = 0u;
            _worldBounds = default(PointerWorldBounds);
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].HardReset();
            }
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

        public bool ApplyGateState(bool isEnabled, uint gateGeneration)
        {
            if (gateGeneration == 0u)
            {
                return false;
            }

            if (_gateGeneration != 0u && gateGeneration != _gateGeneration &&
                !MessageSequenceGate.IsNewer(gateGeneration, _gateGeneration))
            {
                return false;
            }

            bool transitioned = _gateGeneration != gateGeneration || _isEnabled != isEnabled;
            _gateGeneration = gateGeneration;
            _isEnabled = isEnabled;

            if (transitioned)
            {
                for (int i = 0; i < _slots.Length; i++)
                {
                    // Force first-frame snap after re-enable and hide immediately on disable.
                    _slots[i].HasSnappedFirstFrame = false;
                    if (!isEnabled)
                    {
                        _slots[i].IsVisible = false;
                        _slots[i].Alpha = 0f;
                    }
                }
            }

            return true;
        }

        public void OnSeatRevoked(int seatIndex, ulong occupancyGeneration = 0ul)
        {
            if (seatIndex < 0 || seatIndex >= _slots.Length)
            {
                return;
            }

            MirrorSlot slot = _slots[seatIndex];
            if (occupancyGeneration != 0ul && slot.IsActive && occupancyGeneration < slot.OccupancyGeneration)
            {
                return;
            }

            slot.Revoke(occupancyGeneration);
        }

        public int ApplyPoseBatch(in PointerPoseBatch batch, double nowSeconds)
        {
            if (!MatchesSessionEpoch(batch.SessionId, batch.StateEpoch))
            {
                return 0;
            }

            if (!_isEnabled)
            {
                return 0;
            }

            if (_gateGeneration != 0u && batch.GateGeneration != _gateGeneration)
            {
                return 0;
            }

            int accepted = 0;
            IReadOnlyList<PointerPoseSample> samples = batch.Samples;
            for (int i = 0; i < samples.Count; i++)
            {
                if (ApplyPose(samples[i], nowSeconds))
                {
                    accepted++;
                }
            }

            return accepted;
        }

        public bool ApplyPose(in PointerPoseSample sample, double nowSeconds)
        {
            if (!_isEnabled || !sample.HasValidHeader)
            {
                return false;
            }

            if (_gateGeneration != 0u)
            {
                if (sample.GateGeneration != _gateGeneration)
                {
                    return false;
                }
            }
            else if (sample.GateGeneration != 0u)
            {
                _gateGeneration = sample.GateGeneration;
            }

            if (sample.CoordinateSpace != PointerCoordinateSpace.NormalizedContentRect &&
                sample.MapVersion != 0u &&
                _worldBounds.MapVersion != 0u &&
                sample.MapVersion != _worldBounds.MapVersion)
            {
                return false;
            }

            if (!PointerQuantizer.TryDequantizePosition(
                    sample.CoordinateSpace,
                    sample.QuantizedX,
                    sample.QuantizedY,
                    sample.QuantizedZ,
                    in _worldBounds,
                    out float x,
                    out float y,
                    out float z))
            {
                return false;
            }

            if (!TryPrepareSlotForOccupancy(sample.SeatIndex, sample.OccupancyGeneration, out MirrorSlot slot))
            {
                return false;
            }

            if (!slot.PoseGate.TryAccept(sample.Sequence))
            {
                return false;
            }

            ApplyDecodedPose(slot, sample.CoordinateSpace, sample.InputSource, x, y, z, sample.SemanticTargetId, nowSeconds);
            return true;
        }

        public bool ApplyAction(in PointerActionEvent action, double nowSeconds)
        {
            if (!action.HasValidHeader)
            {
                return false;
            }

            if (!_isEnabled && action.ActionKind != PointerActionKind.Hide)
            {
                return false;
            }

            if (action.ActionKind == PointerActionKind.Hide)
            {
                if (_gateGeneration != 0u)
                {
                    bool staleGate = action.GateGeneration != 0u &&
                                     action.GateGeneration != _gateGeneration &&
                                     !MessageSequenceGate.IsNewer(action.GateGeneration, _gateGeneration);
                    if (staleGate || (_isEnabled && action.GateGeneration != _gateGeneration))
                    {
                        return false;
                    }
                }
            }
            else
            {
                if (_gateGeneration != 0u && action.GateGeneration != _gateGeneration)
                {
                    return false;
                }

                if (action.CoordinateSpace != PointerCoordinateSpace.NormalizedContentRect)
                {
                    if (!_worldBounds.IsValidFor(action.CoordinateSpace))
                    {
                        return false;
                    }

                    if (action.MapVersion != 0u && _worldBounds.MapVersion != 0u &&
                        action.MapVersion != _worldBounds.MapVersion)
                    {
                        return false;
                    }
                }
            }

            if (!TryPrepareSlotForOccupancy(action.SeatIndex, action.OccupancyGeneration, out MirrorSlot slot))
            {
                return false;
            }

            if (!slot.ActionGate.TryAccept(action.ActionSequence))
            {
                return false;
            }

            if (action.ActionKind == PointerActionKind.Hide)
            {
                ApplyHideWatermark(slot, action.EffectivePoseSequence);
            }
            else
            {
                slot.LastUpdateSeconds = nowSeconds;
            }

            ActionAccepted?.Invoke(action);
            return true;
        }

        public bool ApplyStyle(in PointerStyleUpdate style)
        {
            if (style.SeatIndex >= _slots.Length || style.OccupancyGeneration == 0ul)
            {
                return false;
            }

            if (!TryPrepareSlotForOccupancy(style.SeatIndex, style.OccupancyGeneration, out MirrorSlot slot))
            {
                return false;
            }

            if (style.StyleVersion == 0u || style.StyleVersion <= slot.StyleVersion)
            {
                return false;
            }

            slot.StyleVersion = style.StyleVersion;
            slot.StyleKey = style.StyleKey;
            StyleChanged?.Invoke(style);
            return true;
        }

        /// <summary>
        /// Applies a late-join or reconnect baseline snapshot.
        /// Never regresses a strictly newer live pose already accepted for a seat while still
        /// adopting any newer StyleVersion/StyleKey.
        /// </summary>
        public bool ApplyBaseline(in PointerBaselineSnapshot baseline, double nowSeconds)
        {
            if (!MatchesSessionEpoch(baseline.SessionId, baseline.StateEpoch))
            {
                return false;
            }

            if (baseline.WorldBounds.IsValid2D &&
                baseline.WorldBounds.MapVersion >= _worldBounds.MapVersion)
            {
                _worldBounds = baseline.WorldBounds;
            }

            if (baseline.GateGeneration != 0u)
            {
                if (_gateGeneration == 0u ||
                    baseline.GateGeneration == _gateGeneration ||
                    MessageSequenceGate.IsNewer(baseline.GateGeneration, _gateGeneration))
                {
                    ApplyGateState(baseline.IsEnabled, baseline.GateGeneration);
                }
            }

            IReadOnlyList<PointerBaselineEntry> entries = baseline.Entries;
            for (int i = 0; i < entries.Count; i++)
            {
                PointerBaselineEntry entry = entries[i];
                if (entry.SeatIndex >= _slots.Length || entry.OccupancyGeneration == 0ul)
                {
                    continue;
                }

                if (!TryPrepareSlotForOccupancy(entry.SeatIndex, entry.OccupancyGeneration, out MirrorSlot slot))
                {
                    continue;
                }

                // Always adopt newer style even if live pose is ahead of baseline pose.
                if (entry.StyleVersion > slot.StyleVersion)
                {
                    slot.StyleVersion = entry.StyleVersion;
                    slot.StyleKey = entry.StyleKey;
                    StyleChanged?.Invoke(new PointerStyleUpdate(
                        entry.SeatIndex,
                        entry.OccupancyGeneration,
                        entry.StyleVersion,
                        entry.StyleKey));
                }

                // Check whether a strictly newer live pose has already been accepted.
                bool hasStrictlyNewerLivePose =
                    slot.PoseGate.HasAcceptedSequence &&
                    entry.EffectivePoseSequence != PointerPresenceConstants.InvalidSequence &&
                    MessageSequenceGate.IsNewer(slot.PoseGate.LastAcceptedSequence, entry.EffectivePoseSequence);

                if (hasStrictlyNewerLivePose)
                {
                    continue;
                }

                // If baseline has no pose sequence at all, never clobber an already accepted live pose.
                if (entry.EffectivePoseSequence == PointerPresenceConstants.InvalidSequence &&
                    slot.PoseGate.HasAcceptedSequence)
                {
                    continue;
                }

                // If gate generation of baseline entry is strictly older than current mirror gate, skip pose.
                if (_gateGeneration != 0u && entry.GateGeneration != 0u &&
                    entry.GateGeneration != _gateGeneration &&
                    !MessageSequenceGate.IsNewer(entry.GateGeneration, _gateGeneration))
                {
                    continue;
                }

                if (entry.EffectivePoseSequence != PointerPresenceConstants.InvalidSequence)
                {
                    bool sameSeqAlreadyHidden =
                        slot.PoseGate.HasAcceptedSequence &&
                        slot.PoseGate.LastAcceptedSequence == entry.EffectivePoseSequence &&
                        slot.HiddenAtCurrentPoseSequence &&
                        !entry.IsHidden;
                    if (sameSeqAlreadyHidden)
                    {
                        continue;
                    }

                    if (!slot.PoseGate.HasAcceptedSequence ||
                        MessageSequenceGate.IsNewer(entry.EffectivePoseSequence, slot.PoseGate.LastAcceptedSequence))
                    {
                        slot.PoseGate.TryAccept(entry.EffectivePoseSequence);
                        slot.HiddenAtCurrentPoseSequence = false;
                    }
                }

                if (entry.IsHidden || !_isEnabled)
                {
                    slot.IsVisible = false;
                    slot.HasSnappedFirstFrame = false;
                    slot.HiddenAtCurrentPoseSequence = entry.IsHidden;
                    slot.Alpha = 0f;
                    continue;
                }

                if (entry.HasPose &&
                    PointerQuantizer.TryDequantizePosition(
                        entry.LatestPose.CoordinateSpace,
                        entry.LatestPose.QuantizedX,
                        entry.LatestPose.QuantizedY,
                        entry.LatestPose.QuantizedZ,
                        in _worldBounds,
                        out float x,
                        out float y,
                        out float z))
                {
                    ApplyDecodedPose(
                        slot,
                        entry.LatestPose.CoordinateSpace,
                        entry.LatestPose.InputSource,
                        x,
                        y,
                        z,
                        entry.LatestPose.SemanticTargetId,
                        nowSeconds);
                }
            }

            return true;
        }

        public void Tick(float deltaTime, double nowSeconds)
        {
            if (!float.IsFinite(deltaTime) || deltaTime < 0f ||
                double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds))
            {
                return;
            }

            for (int i = 0; i < _slots.Length; i++)
            {
                MirrorSlot slot = _slots[i];
                if (!slot.IsActive || !slot.IsVisible)
                {
                    continue;
                }

                if (deltaTime > 0f)
                {
                    float dx = slot.TargetX - slot.CurrentX;
                    float dy = slot.TargetY - slot.CurrentY;
                    float dz = slot.TargetZ - slot.CurrentZ;
                    float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    float t = ComputeSmoothingFactor(_smoothingConfig.LerpSpeed, deltaTime, dist);
                    slot.CurrentX += dx * t;
                    slot.CurrentY += dy * t;
                    slot.CurrentZ += dz * t;
                }

                UpdateIdleFade(slot, nowSeconds);
            }
        }

        public bool TryGetSeatView(int seatIndex, out PointerMirrorSeatView view)
        {
            view = default(PointerMirrorSeatView);
            if (seatIndex < 0 || seatIndex >= _slots.Length || !_slots[seatIndex].IsActive)
            {
                return false;
            }

            view = _slots[seatIndex].ToView();
            return true;
        }

        public void GetVisibleSeats(List<PointerMirrorSeatView> results, bool excludeLocalSeat = false)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();
            for (int i = 0; i < _slots.Length; i++)
            {
                MirrorSlot slot = _slots[i];
                if (!slot.IsActive || !slot.IsVisible)
                {
                    continue;
                }

                if (excludeLocalSeat && i == _localSeatIndex)
                {
                    continue;
                }

                results.Add(slot.ToView());
            }
        }

        private bool MatchesSessionEpoch(SessionId sessionId, uint stateEpoch)
        {
            if (stateEpoch == 0u)
            {
                return false;
            }

            if (_stateEpoch == 0u)
            {
                _sessionId = sessionId;
                _stateEpoch = stateEpoch;
                return true;
            }

            return _sessionId == sessionId && _stateEpoch == stateEpoch;
        }

        private bool TryPrepareSlotForOccupancy(byte seatIndex, ulong incomingOccGen, out MirrorSlot slot)
        {
            slot = null;
            if (seatIndex >= _slots.Length || incomingOccGen == 0ul)
            {
                return false;
            }

            MirrorSlot candidate = _slots[seatIndex];
            if (incomingOccGen < candidate.MinAcceptedOccupancyGeneration)
            {
                return false;
            }

            if (!candidate.IsActive || incomingOccGen > candidate.OccupancyGeneration)
            {
                candidate.ResetForNewOccupancy(incomingOccGen);
            }
            else if (incomingOccGen < candidate.OccupancyGeneration)
            {
                return false;
            }

            slot = candidate;
            return true;
        }

        private static void ApplyDecodedPose(
            MirrorSlot slot,
            PointerCoordinateSpace space,
            PointerInputSourceKind source,
            float x,
            float y,
            float z,
            uint semanticTargetId,
            double nowSeconds)
        {
            bool shouldSnap = !slot.HasSnappedFirstFrame || !slot.IsVisible || slot.CoordinateSpace != space;
            slot.CoordinateSpace = space;
            slot.InputSource = source;
            slot.TargetX = x;
            slot.TargetY = y;
            slot.TargetZ = z;
            slot.SemanticTargetId = semanticTargetId;
            slot.LastUpdateSeconds = nowSeconds;

            if (shouldSnap)
            {
                slot.CurrentX = x;
                slot.CurrentY = y;
                slot.CurrentZ = z;
                slot.HasSnappedFirstFrame = true;
            }

            slot.IsVisible = true;
            slot.HiddenAtCurrentPoseSequence = false;
            slot.Alpha = 1f;
        }

        private static void ApplyHideWatermark(MirrorSlot slot, uint effectivePoseSequence)
        {
            if (effectivePoseSequence == PointerPresenceConstants.InvalidSequence)
            {
                slot.IsVisible = false;
                slot.HasSnappedFirstFrame = false;
                slot.HiddenAtCurrentPoseSequence = true;
                slot.Alpha = 0f;
                return;
            }

            if (slot.PoseGate.HasAcceptedSequence &&
                MessageSequenceGate.IsNewer(slot.PoseGate.LastAcceptedSequence, effectivePoseSequence))
            {
                // A strictly newer pose (e.g. seq+1) already arrived; late Hide(seq) must not hide it.
                return;
            }

            if (!slot.PoseGate.HasAcceptedSequence ||
                MessageSequenceGate.IsNewer(effectivePoseSequence, slot.PoseGate.LastAcceptedSequence))
            {
                slot.PoseGate.TryAccept(effectivePoseSequence);
            }

            slot.IsVisible = false;
            slot.HasSnappedFirstFrame = false;
            slot.HiddenAtCurrentPoseSequence = true;
            slot.Alpha = 0f;
        }

        private void UpdateIdleFade(MirrorSlot slot, double nowSeconds)
        {
            float delay;
            float duration;

            if (slot.InputSource == PointerInputSourceKind.Touch)
            {
                delay = _smoothingConfig.TouchIdleFadeDelaySeconds;
                duration = _smoothingConfig.TouchIdleFadeDurationSeconds;
            }
            else if (slot.InputSource == PointerInputSourceKind.VirtualCursor)
            {
                delay = _smoothingConfig.VirtualCursorIdleFadeDelaySeconds;
                duration = _smoothingConfig.VirtualCursorIdleFadeDurationSeconds;
            }
            else
            {
                slot.Alpha = 1f;
                return;
            }

            double idle = nowSeconds - slot.LastUpdateSeconds;
            if (idle <= delay)
            {
                slot.Alpha = 1f;
                return;
            }

            double fadeElapsed = idle - delay;
            if (fadeElapsed >= duration)
            {
                slot.Alpha = 0f;
                slot.IsVisible = false;
                slot.HasSnappedFirstFrame = false;
                return;
            }

            slot.Alpha = Clamp01(1f - (float)(fadeElapsed / duration));
        }

        private static float Clamp01(float value)
        {
            if (value <= 0f)
            {
                return 0f;
            }

            return value >= 1f ? 1f : value;
        }
    }
}
