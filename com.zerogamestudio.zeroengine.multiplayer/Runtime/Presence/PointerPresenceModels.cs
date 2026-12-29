using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presence
{
    public static class PointerPresenceConstants
    {
        public const int MaxSeats = 32;
        public const int DedicatedServerLocalSeatIndex = -1;
        public const int MaxMtuBatchBytes = 1024;
        public const int PoseBatchHeaderBytes = 64;
        public const int PoseWireEntryBytes = 34;
        public const int DefaultMaxStyleKeyLength = 64;
        public const uint InvalidSequence = 0u;

        /// <summary>
        /// Advances a 1-based uint sequence, wrapping from uint.MaxValue directly to 1u (skipping 0u).
        /// </summary>
        public static uint NextSequence(uint current)
        {
            uint next = unchecked(current + 1u);
            return next == InvalidSequence ? 1u : next;
        }
    }

    public enum PointerCoordinateSpace : byte
    {
        NormalizedContentRect = 0,
        World2D = 1,
        World3D = 2
    }

    public enum PointerInputSourceKind : byte
    {
        Mouse = 0,
        Touch = 1,
        GamepadFocus = 2,
        VirtualCursor = 3
    }

    public enum PointerActionKind : byte
    {
        ClickPulse = 0,
        Ping = 1,
        DragStart = 2,
        DragEnd = 3,
        Hide = 4
    }

    public enum PointerPresenceBudgetTier : byte
    {
        Tier1To4 = 0,
        Tier5To8 = 1,
        Tier9To16 = 2,
        Tier17To32 = 3
    }

    /// <summary>
    /// Finite non-zero world coordinate bounds used to quantize World2D and World3D pointer positions.
    /// </summary>
    public readonly struct PointerWorldBounds : IEquatable<PointerWorldBounds>
    {
        public PointerWorldBounds(
            float minX,
            float maxX,
            float minY,
            float maxY,
            float minZ,
            float maxZ,
            uint mapVersion = 1u)
        {
            MinX = minX;
            MaxX = maxX;
            MinY = minY;
            MaxY = maxY;
            MinZ = minZ;
            MaxZ = maxZ;
            MapVersion = mapVersion;
        }

        public float MinX { get; }
        public float MaxX { get; }
        public float MinY { get; }
        public float MaxY { get; }
        public float MinZ { get; }
        public float MaxZ { get; }
        public uint MapVersion { get; }

        public static PointerWorldBounds Create2D(float minX, float maxX, float minY, float maxY, uint mapVersion = 1u)
        {
            return new PointerWorldBounds(minX, maxX, minY, maxY, 0f, 0f, mapVersion);
        }

        public static PointerWorldBounds Create3D(
            float minX,
            float maxX,
            float minY,
            float maxY,
            float minZ,
            float maxZ,
            uint mapVersion = 1u)
        {
            return new PointerWorldBounds(minX, maxX, minY, maxY, minZ, maxZ, mapVersion);
        }

        public bool IsValid2D =>
            IsFiniteNonZeroRange(MinX, MaxX) &&
            IsFiniteNonZeroRange(MinY, MaxY) &&
            float.IsFinite(MinZ) &&
            float.IsFinite(MaxZ) &&
            MaxZ >= MinZ;

        public bool IsValid3D =>
            IsFiniteNonZeroRange(MinX, MaxX) &&
            IsFiniteNonZeroRange(MinY, MaxY) &&
            IsFiniteNonZeroRange(MinZ, MaxZ);

        public bool IsValidFor(PointerCoordinateSpace space)
        {
            switch (space)
            {
                case PointerCoordinateSpace.NormalizedContentRect:
                    return true;
                case PointerCoordinateSpace.World2D:
                    return IsValid2D;
                case PointerCoordinateSpace.World3D:
                    return IsValid3D;
                default:
                    return false;
            }
        }

        public bool Contains(float x, float y, float z, PointerCoordinateSpace space)
        {
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                return false;
            }

            switch (space)
            {
                case PointerCoordinateSpace.NormalizedContentRect:
                    return x >= 0f && x <= 1f && y >= 0f && y <= 1f;
                case PointerCoordinateSpace.World2D:
                    return IsValid2D && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
                case PointerCoordinateSpace.World3D:
                    return IsValid3D &&
                           x >= MinX && x <= MaxX &&
                           y >= MinY && y <= MaxY &&
                           z >= MinZ && z <= MaxZ;
                default:
                    return false;
            }
        }

        public bool Equals(PointerWorldBounds other)
        {
            return MinX.Equals(other.MinX) &&
                   MaxX.Equals(other.MaxX) &&
                   MinY.Equals(other.MinY) &&
                   MaxY.Equals(other.MaxY) &&
                   MinZ.Equals(other.MinZ) &&
                   MaxZ.Equals(other.MaxZ) &&
                   MapVersion == other.MapVersion;
        }

        public override bool Equals(object obj)
        {
            return obj is PointerWorldBounds other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(MinX, MaxX, MinY, MaxY, MinZ, MaxZ, MapVersion);
        }

        public static bool operator ==(PointerWorldBounds left, PointerWorldBounds right) => left.Equals(right);
        public static bool operator !=(PointerWorldBounds left, PointerWorldBounds right) => !left.Equals(right);

        internal static bool IsFiniteNonZeroRange(float min, float max)
        {
            if (!float.IsFinite(min) || !float.IsFinite(max) || max <= min)
            {
                return false;
            }

            double extent = (double)max - min;
            return !double.IsNaN(extent) && !double.IsInfinity(extent) && extent > 0d;
        }
    }

    /// <summary>
    /// 16-bit normalized and bounded-world coordinate quantizer rejecting NaN, Infinity,
    /// zero-extent bounds, and out-of-range coordinates (unless clamping is explicitly requested).
    /// </summary>
    public static class PointerQuantizer
    {
        public const ushort MaxQuantizedValue = ushort.MaxValue;

        public static bool TryQuantizeNormalized(float value, out ushort quantized, bool clamp = false)
        {
            quantized = 0;
            if (!float.IsFinite(value))
            {
                return false;
            }

            if (value < 0f || value > 1f)
            {
                if (!clamp)
                {
                    return false;
                }

                value = value < 0f ? 0f : 1f;
            }

            double scaled = Math.Round((double)value * MaxQuantizedValue, MidpointRounding.AwayFromZero);
            if (scaled < 0d)
            {
                scaled = 0d;
            }
            else if (scaled > MaxQuantizedValue)
            {
                scaled = MaxQuantizedValue;
            }

            quantized = (ushort)scaled;
            return true;
        }

        public static float DequantizeNormalized(ushort quantized)
        {
            return (float)((double)quantized / MaxQuantizedValue);
        }

        public static bool TryQuantizeWorldAxis(
            float value,
            float min,
            float max,
            out ushort quantized,
            bool clamp = false)
        {
            quantized = 0;
            if (!float.IsFinite(value) || !PointerWorldBounds.IsFiniteNonZeroRange(min, max))
            {
                return false;
            }

            if (value < min || value > max)
            {
                if (!clamp)
                {
                    return false;
                }

                value = value < min ? min : max;
            }

            double extent = (double)max - min;
            double normalized = ((double)value - min) / extent;
            if (double.IsNaN(normalized) || double.IsInfinity(normalized))
            {
                return false;
            }

            if (normalized < 0d)
            {
                normalized = 0d;
            }
            else if (normalized > 1d)
            {
                normalized = 1d;
            }

            double scaled = Math.Round(normalized * MaxQuantizedValue, MidpointRounding.AwayFromZero);
            quantized = (ushort)Math.Clamp((int)scaled, 0, MaxQuantizedValue);
            return true;
        }

        public static bool TryDequantizeWorldAxis(ushort quantized, float min, float max, out float value)
        {
            value = 0f;
            if (!PointerWorldBounds.IsFiniteNonZeroRange(min, max))
            {
                return false;
            }

            double extent = (double)max - min;
            double reconstructed = min + ((double)quantized / MaxQuantizedValue) * extent;
            if (double.IsNaN(reconstructed) || double.IsInfinity(reconstructed))
            {
                return false;
            }

            float result = (float)reconstructed;
            if (!float.IsFinite(result))
            {
                return false;
            }

            value = result;
            return true;
        }

        public static bool TryQuantizePosition(
            PointerCoordinateSpace space,
            float x,
            float y,
            float z,
            in PointerWorldBounds bounds,
            out ushort quantizedX,
            out ushort quantizedY,
            out ushort quantizedZ,
            bool clamp = false)
        {
            quantizedX = 0;
            quantizedY = 0;
            quantizedZ = 0;

            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            {
                return false;
            }

            switch (space)
            {
                case PointerCoordinateSpace.NormalizedContentRect:
                    return TryQuantizeNormalized(x, out quantizedX, clamp) &&
                           TryQuantizeNormalized(y, out quantizedY, clamp);

                case PointerCoordinateSpace.World2D:
                    if (!bounds.IsValid2D)
                    {
                        return false;
                    }

                    return TryQuantizeWorldAxis(x, bounds.MinX, bounds.MaxX, out quantizedX, clamp) &&
                           TryQuantizeWorldAxis(y, bounds.MinY, bounds.MaxY, out quantizedY, clamp);

                case PointerCoordinateSpace.World3D:
                    if (!bounds.IsValid3D)
                    {
                        return false;
                    }

                    return TryQuantizeWorldAxis(x, bounds.MinX, bounds.MaxX, out quantizedX, clamp) &&
                           TryQuantizeWorldAxis(y, bounds.MinY, bounds.MaxY, out quantizedY, clamp) &&
                           TryQuantizeWorldAxis(z, bounds.MinZ, bounds.MaxZ, out quantizedZ, clamp);

                default:
                    return false;
            }
        }

        public static bool TryDequantizePosition(
            PointerCoordinateSpace space,
            ushort quantizedX,
            ushort quantizedY,
            ushort quantizedZ,
            in PointerWorldBounds bounds,
            out float x,
            out float y,
            out float z)
        {
            x = 0f;
            y = 0f;
            z = 0f;

            switch (space)
            {
                case PointerCoordinateSpace.NormalizedContentRect:
                    x = DequantizeNormalized(quantizedX);
                    y = DequantizeNormalized(quantizedY);
                    z = 0f;
                    return true;

                case PointerCoordinateSpace.World2D:
                    if (!bounds.IsValid2D)
                    {
                        return false;
                    }

                    return TryDequantizeWorldAxis(quantizedX, bounds.MinX, bounds.MaxX, out x) &&
                           TryDequantizeWorldAxis(quantizedY, bounds.MinY, bounds.MaxY, out y);

                case PointerCoordinateSpace.World3D:
                    if (!bounds.IsValid3D)
                    {
                        return false;
                    }

                    return TryDequantizeWorldAxis(quantizedX, bounds.MinX, bounds.MaxX, out x) &&
                           TryDequantizeWorldAxis(quantizedY, bounds.MinY, bounds.MaxY, out y) &&
                           TryDequantizeWorldAxis(quantizedZ, bounds.MinZ, bounds.MaxZ, out z);

                default:
                    return false;
            }
        }
    }

    public readonly struct PointerPoseSample : IEquatable<PointerPoseSample>
    {
        public PointerPoseSample(
            uint sequence,
            byte seatIndex,
            ulong occupancyGeneration,
            uint gateGeneration,
            PointerCoordinateSpace coordinateSpace,
            PointerInputSourceKind inputSource,
            ushort quantizedX,
            ushort quantizedY,
            ushort quantizedZ = 0,
            uint semanticTargetId = 0u,
            uint mapVersion = 0u)
        {
            Sequence = sequence;
            SeatIndex = seatIndex;
            OccupancyGeneration = occupancyGeneration;
            GateGeneration = gateGeneration;
            CoordinateSpace = coordinateSpace;
            InputSource = inputSource;
            QuantizedX = quantizedX;
            QuantizedY = quantizedY;
            QuantizedZ = quantizedZ;
            SemanticTargetId = semanticTargetId;
            MapVersion = mapVersion;
        }

        public uint Sequence { get; }
        public byte SeatIndex { get; }
        public ulong OccupancyGeneration { get; }
        public uint GateGeneration { get; }
        public PointerCoordinateSpace CoordinateSpace { get; }
        public PointerInputSourceKind InputSource { get; }
        public ushort QuantizedX { get; }
        public ushort QuantizedY { get; }
        public ushort QuantizedZ { get; }
        public uint SemanticTargetId { get; }
        public uint MapVersion { get; }

        public bool HasValidHeader =>
            Sequence != PointerPresenceConstants.InvalidSequence &&
            SeatIndex < PointerPresenceConstants.MaxSeats &&
            OccupancyGeneration != 0ul &&
            CoordinateSpace <= PointerCoordinateSpace.World3D &&
            InputSource <= PointerInputSourceKind.VirtualCursor;

        public PointerPoseSample WithGateGeneration(uint gateGeneration)
        {
            return new PointerPoseSample(
                Sequence,
                SeatIndex,
                OccupancyGeneration,
                gateGeneration,
                CoordinateSpace,
                InputSource,
                QuantizedX,
                QuantizedY,
                QuantizedZ,
                SemanticTargetId,
                MapVersion);
        }

        public bool Equals(PointerPoseSample other)
        {
            return Sequence == other.Sequence &&
                   SeatIndex == other.SeatIndex &&
                   OccupancyGeneration == other.OccupancyGeneration &&
                   GateGeneration == other.GateGeneration &&
                   CoordinateSpace == other.CoordinateSpace &&
                   InputSource == other.InputSource &&
                   QuantizedX == other.QuantizedX &&
                   QuantizedY == other.QuantizedY &&
                   QuantizedZ == other.QuantizedZ &&
                   SemanticTargetId == other.SemanticTargetId &&
                   MapVersion == other.MapVersion;
        }

        public override bool Equals(object obj)
        {
            return obj is PointerPoseSample other && Equals(other);
        }

        public override int GetHashCode()
        {
            int h1 = HashCode.Combine(Sequence, SeatIndex, OccupancyGeneration, GateGeneration, (int)CoordinateSpace, (int)InputSource);
            int h2 = HashCode.Combine(QuantizedX, QuantizedY, QuantizedZ, SemanticTargetId, MapVersion);
            return HashCode.Combine(h1, h2);
        }

        public static bool operator ==(PointerPoseSample left, PointerPoseSample right) => left.Equals(right);
        public static bool operator !=(PointerPoseSample left, PointerPoseSample right) => !left.Equals(right);
    }

    public readonly struct PointerActionEvent : IEquatable<PointerActionEvent>
    {
        public PointerActionEvent(
            uint actionSequence,
            byte seatIndex,
            ulong occupancyGeneration,
            uint gateGeneration,
            PointerActionKind actionKind,
            PointerCoordinateSpace coordinateSpace,
            PointerInputSourceKind inputSource,
            ushort quantizedX,
            ushort quantizedY,
            ushort quantizedZ = 0,
            byte actionStyleId = 0,
            uint effectivePoseSequence = 0u,
            uint semanticTargetId = 0u,
            uint mapVersion = 0u)
        {
            ActionSequence = actionSequence;
            SeatIndex = seatIndex;
            OccupancyGeneration = occupancyGeneration;
            GateGeneration = gateGeneration;
            ActionKind = actionKind;
            CoordinateSpace = coordinateSpace;
            InputSource = inputSource;
            QuantizedX = quantizedX;
            QuantizedY = quantizedY;
            QuantizedZ = quantizedZ;
            ActionStyleId = actionStyleId;
            EffectivePoseSequence = effectivePoseSequence;
            SemanticTargetId = semanticTargetId;
            MapVersion = mapVersion;
        }

        public uint ActionSequence { get; }
        public byte SeatIndex { get; }
        public ulong OccupancyGeneration { get; }
        public uint GateGeneration { get; }
        public PointerActionKind ActionKind { get; }
        public PointerCoordinateSpace CoordinateSpace { get; }
        public PointerInputSourceKind InputSource { get; }
        public ushort QuantizedX { get; }
        public ushort QuantizedY { get; }
        public ushort QuantizedZ { get; }
        public byte ActionStyleId { get; }
        public uint EffectivePoseSequence { get; }
        public uint SemanticTargetId { get; }
        public uint MapVersion { get; }

        public bool HasValidHeader =>
            ActionSequence != PointerPresenceConstants.InvalidSequence &&
            SeatIndex < PointerPresenceConstants.MaxSeats &&
            OccupancyGeneration != 0ul &&
            ActionKind <= PointerActionKind.Hide &&
            CoordinateSpace <= PointerCoordinateSpace.World3D &&
            InputSource <= PointerInputSourceKind.VirtualCursor;

        public PointerActionEvent WithEffectiveWatermark(uint gateGeneration, uint effectivePoseSequence)
        {
            return new PointerActionEvent(
                ActionSequence,
                SeatIndex,
                OccupancyGeneration,
                gateGeneration,
                ActionKind,
                CoordinateSpace,
                InputSource,
                QuantizedX,
                QuantizedY,
                QuantizedZ,
                ActionStyleId,
                effectivePoseSequence,
                SemanticTargetId,
                MapVersion);
        }

        public bool Equals(PointerActionEvent other)
        {
            return ActionSequence == other.ActionSequence &&
                   SeatIndex == other.SeatIndex &&
                   OccupancyGeneration == other.OccupancyGeneration &&
                   GateGeneration == other.GateGeneration &&
                   ActionKind == other.ActionKind &&
                   CoordinateSpace == other.CoordinateSpace &&
                   InputSource == other.InputSource &&
                   QuantizedX == other.QuantizedX &&
                   QuantizedY == other.QuantizedY &&
                   QuantizedZ == other.QuantizedZ &&
                   ActionStyleId == other.ActionStyleId &&
                   EffectivePoseSequence == other.EffectivePoseSequence &&
                   SemanticTargetId == other.SemanticTargetId &&
                   MapVersion == other.MapVersion;
        }

        public override bool Equals(object obj)
        {
            return obj is PointerActionEvent other && Equals(other);
        }

        public override int GetHashCode()
        {
            int h1 = HashCode.Combine(ActionSequence, SeatIndex, OccupancyGeneration, GateGeneration, (int)ActionKind, (int)CoordinateSpace);
            int h2 = HashCode.Combine((int)InputSource, QuantizedX, QuantizedY, QuantizedZ, ActionStyleId, EffectivePoseSequence, SemanticTargetId, MapVersion);
            return HashCode.Combine(h1, h2);
        }

        public static bool operator ==(PointerActionEvent left, PointerActionEvent right) => left.Equals(right);
        public static bool operator !=(PointerActionEvent left, PointerActionEvent right) => !left.Equals(right);
    }

    public readonly struct PointerStyleUpdate : IEquatable<PointerStyleUpdate>
    {
        private readonly string _styleKey;

        public PointerStyleUpdate(
            byte seatIndex,
            ulong occupancyGeneration,
            uint styleVersion,
            string styleKey)
        {
            SeatIndex = seatIndex;
            OccupancyGeneration = occupancyGeneration;
            StyleVersion = styleVersion;
            _styleKey = styleKey ?? string.Empty;
        }

        public byte SeatIndex { get; }
        public ulong OccupancyGeneration { get; }
        public uint StyleVersion { get; }
        public string StyleKey => _styleKey ?? string.Empty;

        public bool Equals(PointerStyleUpdate other)
        {
            return SeatIndex == other.SeatIndex &&
                   OccupancyGeneration == other.OccupancyGeneration &&
                   StyleVersion == other.StyleVersion &&
                   string.Equals(StyleKey, other.StyleKey, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is PointerStyleUpdate other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(SeatIndex, OccupancyGeneration, StyleVersion, StringComparer.Ordinal.GetHashCode(StyleKey));
        }

        public static bool operator ==(PointerStyleUpdate left, PointerStyleUpdate right) => left.Equals(right);
        public static bool operator !=(PointerStyleUpdate left, PointerStyleUpdate right) => !left.Equals(right);
    }

    public readonly struct PointerBaselineEntry : IEquatable<PointerBaselineEntry>
    {
        private readonly string _styleKey;

        public PointerBaselineEntry(
            byte seatIndex,
            ulong occupancyGeneration,
            uint gateGeneration,
            uint effectivePoseSequence,
            bool isHidden,
            bool hasPose,
            PointerPoseSample latestPose,
            uint styleVersion,
            string styleKey)
        {
            SeatIndex = seatIndex;
            OccupancyGeneration = occupancyGeneration;
            GateGeneration = gateGeneration;
            EffectivePoseSequence = effectivePoseSequence;
            IsHidden = isHidden;
            HasPose = hasPose;
            LatestPose = latestPose;
            StyleVersion = styleVersion;
            _styleKey = styleKey ?? string.Empty;
        }

        public byte SeatIndex { get; }
        public ulong OccupancyGeneration { get; }
        public uint GateGeneration { get; }
        public uint EffectivePoseSequence { get; }
        public bool IsHidden { get; }
        public bool HasPose { get; }
        public PointerPoseSample LatestPose { get; }
        public uint StyleVersion { get; }
        public string StyleKey => _styleKey ?? string.Empty;

        public bool Equals(PointerBaselineEntry other)
        {
            return SeatIndex == other.SeatIndex &&
                   OccupancyGeneration == other.OccupancyGeneration &&
                   GateGeneration == other.GateGeneration &&
                   EffectivePoseSequence == other.EffectivePoseSequence &&
                   IsHidden == other.IsHidden &&
                   HasPose == other.HasPose &&
                   LatestPose.Equals(other.LatestPose) &&
                   StyleVersion == other.StyleVersion &&
                   string.Equals(StyleKey, other.StyleKey, StringComparison.Ordinal);
        }

        public override bool Equals(object obj)
        {
            return obj is PointerBaselineEntry other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                SeatIndex,
                OccupancyGeneration,
                GateGeneration,
                EffectivePoseSequence,
                IsHidden,
                HasPose,
                StyleVersion,
                StringComparer.Ordinal.GetHashCode(StyleKey));
        }

        public static bool operator ==(PointerBaselineEntry left, PointerBaselineEntry right) => left.Equals(right);
        public static bool operator !=(PointerBaselineEntry left, PointerBaselineEntry right) => !left.Equals(right);
    }

    public readonly struct PointerBaselineSnapshot
    {
        private readonly IReadOnlyList<PointerBaselineEntry> _entries;

        public PointerBaselineSnapshot(
            SessionId sessionId,
            uint stateEpoch,
            bool isEnabled,
            uint gateGeneration,
            PointerWorldBounds worldBounds,
            IReadOnlyList<PointerBaselineEntry> entries)
        {
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            IsEnabled = isEnabled;
            GateGeneration = gateGeneration;
            WorldBounds = worldBounds;
            _entries = entries ?? Array.Empty<PointerBaselineEntry>();
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public bool IsEnabled { get; }
        public uint GateGeneration { get; }
        public PointerWorldBounds WorldBounds { get; }
        public IReadOnlyList<PointerBaselineEntry> Entries => _entries ?? Array.Empty<PointerBaselineEntry>();
    }

    public readonly struct PointerPoseBatch
    {
        private readonly IReadOnlyList<PointerPoseSample> _samples;

        public PointerPoseBatch(
            SessionId sessionId,
            uint stateEpoch,
            uint gateGeneration,
            int estimatedWireBytes,
            IReadOnlyList<PointerPoseSample> samples)
        {
            SessionId = sessionId;
            StateEpoch = stateEpoch;
            GateGeneration = gateGeneration;
            EstimatedWireBytes = estimatedWireBytes;
            _samples = samples ?? Array.Empty<PointerPoseSample>();
        }

        public SessionId SessionId { get; }
        public uint StateEpoch { get; }
        public uint GateGeneration { get; }
        public int EstimatedWireBytes { get; }
        public IReadOnlyList<PointerPoseSample> Samples => _samples ?? Array.Empty<PointerPoseSample>();
    }

    public readonly struct PointerPumpResult : IEquatable<PointerPumpResult>
    {
        public PointerPumpResult(int batchesSent, int posesSent, int bytesSent)
        {
            BatchesSent = batchesSent;
            PosesSent = posesSent;
            BytesSent = bytesSent;
        }

        public int BatchesSent { get; }
        public int PosesSent { get; }
        public int BytesSent { get; }

        public bool Equals(PointerPumpResult other)
        {
            return BatchesSent == other.BatchesSent &&
                   PosesSent == other.PosesSent &&
                   BytesSent == other.BytesSent;
        }

        public override bool Equals(object obj)
        {
            return obj is PointerPumpResult other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(BatchesSent, PosesSent, BytesSent);
        }

        public static bool operator ==(PointerPumpResult left, PointerPumpResult right) => left.Equals(right);
        public static bool operator !=(PointerPumpResult left, PointerPumpResult right) => !left.Equals(right);
    }

    public readonly struct PointerPresenceTierBudget : IEquatable<PointerPresenceTierBudget>
    {
        public PointerPresenceTierBudget(
            PointerPresenceBudgetTier tier,
            float maxSendHzPerSeat,
            float ingressRatePerSecond,
            float ingressBurstTokens,
            int maxBatchBytes,
            int maxRoomBytesPerSecond,
            int maxBatchesPerPump)
        {
            int minBatchBytes = PointerPresenceConstants.PoseBatchHeaderBytes + PointerPresenceConstants.PoseWireEntryBytes;
            Tier = tier;
            MaxSendHzPerSeat = maxSendHzPerSeat > 0f && float.IsFinite(maxSendHzPerSeat) ? maxSendHzPerSeat : 10f;
            IngressRatePerSecond = ingressRatePerSecond > 0f && float.IsFinite(ingressRatePerSecond)
                ? ingressRatePerSecond
                : MaxSendHzPerSeat;
            IngressBurstTokens = ingressBurstTokens >= 1f && float.IsFinite(ingressBurstTokens)
                ? ingressBurstTokens
                : Math.Max(2f, IngressRatePerSecond * 0.5f);
            MaxBatchBytes = Math.Clamp(maxBatchBytes, minBatchBytes, PointerPresenceConstants.MaxMtuBatchBytes);
            MaxRoomBytesPerSecond = Math.Max(MaxBatchBytes, maxRoomBytesPerSecond);
            MaxBatchesPerPump = Math.Max(1, maxBatchesPerPump);
        }

        public PointerPresenceBudgetTier Tier { get; }
        public float MaxSendHzPerSeat { get; }
        public float IngressRatePerSecond { get; }
        public float IngressBurstTokens { get; }
        public int MaxBatchBytes { get; }
        public int MaxRoomBytesPerSecond { get; }
        public int MaxBatchesPerPump { get; }

        public int MaxPosesPerBatch =>
            Math.Max(1, (MaxBatchBytes - PointerPresenceConstants.PoseBatchHeaderBytes) / PointerPresenceConstants.PoseWireEntryBytes);

        public double MinSendIntervalSeconds => 1d / MaxSendHzPerSeat;

        public bool Equals(PointerPresenceTierBudget other)
        {
            return Tier == other.Tier &&
                   MaxSendHzPerSeat.Equals(other.MaxSendHzPerSeat) &&
                   IngressRatePerSecond.Equals(other.IngressRatePerSecond) &&
                   IngressBurstTokens.Equals(other.IngressBurstTokens) &&
                   MaxBatchBytes == other.MaxBatchBytes &&
                   MaxRoomBytesPerSecond == other.MaxRoomBytesPerSecond &&
                   MaxBatchesPerPump == other.MaxBatchesPerPump;
        }

        public override bool Equals(object obj)
        {
            return obj is PointerPresenceTierBudget other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                (int)Tier,
                MaxSendHzPerSeat,
                IngressRatePerSecond,
                IngressBurstTokens,
                MaxBatchBytes,
                MaxRoomBytesPerSecond,
                MaxBatchesPerPump);
        }

        public static bool operator ==(PointerPresenceTierBudget left, PointerPresenceTierBudget right) => left.Equals(right);
        public static bool operator !=(PointerPresenceTierBudget left, PointerPresenceTierBudget right) => !left.Equals(right);
    }

    /// <summary>
    /// Tiered room-size pointer presence budgets (1-4P / 5-8P / 9-16P / 17-32P) with MTU-safe
    /// (&lt;= 1024B) batching caps and per-seat ingress token-bucket parameters.
    /// </summary>
    public sealed class PointerPresenceBudgetConfig
    {
        public PointerPresenceBudgetConfig(
            PointerPresenceTierBudget tier1To4,
            PointerPresenceTierBudget tier5To8,
            PointerPresenceTierBudget tier9To16,
            PointerPresenceTierBudget tier17To32,
            float actionRatePerSecond = 8f,
            float actionBurstTokens = 6f,
            float styleRatePerSecond = 4f,
            float styleBurstTokens = 4f,
            int maxStyleKeyLength = PointerPresenceConstants.DefaultMaxStyleKeyLength)
        {
            Tier1To4 = tier1To4;
            Tier5To8 = tier5To8;
            Tier9To16 = tier9To16;
            Tier17To32 = tier17To32;
            ActionRatePerSecond = actionRatePerSecond > 0f && float.IsFinite(actionRatePerSecond) ? actionRatePerSecond : 8f;
            ActionBurstTokens = actionBurstTokens >= 1f && float.IsFinite(actionBurstTokens) ? actionBurstTokens : 6f;
            StyleRatePerSecond = styleRatePerSecond > 0f && float.IsFinite(styleRatePerSecond) ? styleRatePerSecond : 4f;
            StyleBurstTokens = styleBurstTokens >= 1f && float.IsFinite(styleBurstTokens) ? styleBurstTokens : 4f;
            MaxStyleKeyLength = Math.Clamp(maxStyleKeyLength, 8, 128);
        }

        public PointerPresenceTierBudget Tier1To4 { get; }
        public PointerPresenceTierBudget Tier5To8 { get; }
        public PointerPresenceTierBudget Tier9To16 { get; }
        public PointerPresenceTierBudget Tier17To32 { get; }
        public float ActionRatePerSecond { get; }
        public float ActionBurstTokens { get; }
        public float StyleRatePerSecond { get; }
        public float StyleBurstTokens { get; }
        public int MaxStyleKeyLength { get; }

        public static PointerPresenceBudgetConfig Default => new PointerPresenceBudgetConfig(
            tier1To4: new PointerPresenceTierBudget(
                PointerPresenceBudgetTier.Tier1To4,
                maxSendHzPerSeat: 30f,
                ingressRatePerSecond: 35f,
                ingressBurstTokens: 15f,
                maxBatchBytes: PointerPresenceConstants.MaxMtuBatchBytes,
                maxRoomBytesPerSecond: 8192,
                maxBatchesPerPump: 2),
            tier5To8: new PointerPresenceTierBudget(
                PointerPresenceBudgetTier.Tier5To8,
                maxSendHzPerSeat: 20f,
                ingressRatePerSecond: 25f,
                ingressBurstTokens: 12f,
                maxBatchBytes: PointerPresenceConstants.MaxMtuBatchBytes,
                maxRoomBytesPerSecond: 12288,
                maxBatchesPerPump: 2),
            tier9To16: new PointerPresenceTierBudget(
                PointerPresenceBudgetTier.Tier9To16,
                maxSendHzPerSeat: 12f,
                ingressRatePerSecond: 16f,
                ingressBurstTokens: 8f,
                maxBatchBytes: PointerPresenceConstants.MaxMtuBatchBytes,
                maxRoomBytesPerSecond: 16384,
                maxBatchesPerPump: 3),
            tier17To32: new PointerPresenceTierBudget(
                PointerPresenceBudgetTier.Tier17To32,
                maxSendHzPerSeat: 8f,
                ingressRatePerSecond: 12f,
                ingressBurstTokens: 6f,
                maxBatchBytes: PointerPresenceConstants.MaxMtuBatchBytes,
                maxRoomBytesPerSecond: 20480,
                maxBatchesPerPump: 4));

        public PointerPresenceTierBudget Evaluate(int activeSeatCount)
        {
            int count = activeSeatCount < 1 ? 1 : activeSeatCount;
            if (count <= 4)
            {
                return Tier1To4;
            }

            if (count <= 8)
            {
                return Tier5To8;
            }

            if (count <= 16)
            {
                return Tier9To16;
            }

            return Tier17To32;
        }
    }

    /// <summary>
    /// Deterministic monotonic-time token bucket rate limiter with zero allocations on hot path.
    /// </summary>
    public sealed class TokenBucketRateLimiter
    {
        private double _refillRatePerSecond;
        private double _burstCapacity;
        private double _tokens;
        private double _lastTimestampSeconds;
        private bool _initialized;

        public TokenBucketRateLimiter(double refillRatePerSecond, double burstCapacity)
        {
            Configure(refillRatePerSecond, burstCapacity);
            Reset();
        }

        public double RefillRatePerSecond => _refillRatePerSecond;
        public double BurstCapacity => _burstCapacity;
        public double AvailableTokens => _tokens;

        public void Configure(double refillRatePerSecond, double burstCapacity)
        {
            _refillRatePerSecond = refillRatePerSecond > 0d && !double.IsNaN(refillRatePerSecond) && !double.IsInfinity(refillRatePerSecond)
                ? refillRatePerSecond
                : 1d;
            _burstCapacity = burstCapacity >= 1d && !double.IsNaN(burstCapacity) && !double.IsInfinity(burstCapacity)
                ? burstCapacity
                : 1d;
            if (_tokens > _burstCapacity)
            {
                _tokens = _burstCapacity;
            }
        }

        public bool TryConsume(double nowSeconds, double cost = 1d)
        {
            if (double.IsNaN(nowSeconds) || double.IsInfinity(nowSeconds) ||
                double.IsNaN(cost) || double.IsInfinity(cost) || cost <= 0d)
            {
                return false;
            }

            if (!_initialized)
            {
                _initialized = true;
                _lastTimestampSeconds = nowSeconds;
                _tokens = _burstCapacity;
            }
            else if (nowSeconds > _lastTimestampSeconds)
            {
                double elapsed = nowSeconds - _lastTimestampSeconds;
                _tokens = Math.Min(_burstCapacity, _tokens + elapsed * _refillRatePerSecond);
                _lastTimestampSeconds = nowSeconds;
            }

            if (_tokens + 1e-9 < cost)
            {
                return false;
            }

            _tokens = Math.Max(0d, _tokens - cost);
            return true;
        }

        public void Reset()
        {
            _initialized = false;
            _lastTimestampSeconds = 0d;
            _tokens = _burstCapacity;
        }
    }
}
