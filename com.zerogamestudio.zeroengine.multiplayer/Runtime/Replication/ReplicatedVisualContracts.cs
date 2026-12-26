using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Replication
{
    /// <summary>
    /// Common identity header shared by replicated persistent visual states and reconnect baselines.
    /// </summary>
    public readonly struct ReplicatedVisualEnvelope : IEquatable<ReplicatedVisualEnvelope>
    {
        public uint Epoch { get; }
        public uint RoomGeneration { get; }
        public NetworkEntityKey Entity { get; }
        public uint Revision { get; }
        public uint AuthorityTick { get; }

        public ReplicatedVisualEnvelope(
            uint epoch,
            uint roomGeneration,
            NetworkEntityKey entity,
            uint revision,
            uint authorityTick)
        {
            Epoch = epoch;
            RoomGeneration = roomGeneration;
            Entity = entity;
            Revision = revision;
            AuthorityTick = authorityTick;
        }

        public bool IsValid => Epoch != 0u && Revision != 0u;

        public bool Equals(ReplicatedVisualEnvelope other) =>
            Epoch == other.Epoch &&
            RoomGeneration == other.RoomGeneration &&
            Entity == other.Entity &&
            Revision == other.Revision &&
            AuthorityTick == other.AuthorityTick;

        public override bool Equals(object obj) => obj is ReplicatedVisualEnvelope other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Epoch, RoomGeneration, Entity, Revision, AuthorityTick);
        public static bool operator ==(ReplicatedVisualEnvelope a, ReplicatedVisualEnvelope b) => a.Equals(b);
        public static bool operator !=(ReplicatedVisualEnvelope a, ReplicatedVisualEnvelope b) => !a.Equals(b);
    }

    /// <summary>
    /// Monotonic epoch/room/revision acceptance gate for per-entity persistent visual states.
    /// Rejects stale epochs, previous room generations, old entity generations, and out-of-order revisions.
    /// </summary>
    public sealed class ReplicatedVisualStateGate
    {
        private uint _epoch;
        private uint _roomGeneration;
        private uint _entityGeneration;
        private uint _lastRevision;

        public uint Epoch => _epoch;
        public uint RoomGeneration => _roomGeneration;
        public uint LastRevision => _lastRevision;

        public void Reset()
        {
            _epoch = 0u;
            _roomGeneration = 0u;
            _entityGeneration = 0u;
            _lastRevision = 0u;
        }

        public bool TryAccept(in ReplicatedVisualEnvelope envelope, bool isBaseline = false)
        {
            if (!envelope.IsValid)
                return false;

            if (_epoch != 0u && envelope.Epoch < _epoch)
                return false;

            if (envelope.Epoch > _epoch)
            {
                _epoch = envelope.Epoch;
                _roomGeneration = envelope.RoomGeneration;
                _entityGeneration = envelope.Entity.Generation;
                _lastRevision = envelope.Revision;
                return true;
            }

            if (envelope.RoomGeneration < _roomGeneration)
                return false;

            if (envelope.RoomGeneration > _roomGeneration)
            {
                _roomGeneration = envelope.RoomGeneration;
                _entityGeneration = envelope.Entity.Generation;
                _lastRevision = envelope.Revision;
                return true;
            }

            if (envelope.Entity.IsValid)
            {
                if (_entityGeneration != 0u && envelope.Entity.Generation < _entityGeneration)
                    return false;
                if (envelope.Entity.Generation > _entityGeneration)
                {
                    _entityGeneration = envelope.Entity.Generation;
                    _lastRevision = envelope.Revision;
                    return true;
                }
            }

            if (isBaseline)
            {
                if (envelope.Revision < _lastRevision)
                    return false;
                _lastRevision = envelope.Revision;
                return true;
            }

            if (envelope.Revision <= _lastRevision)
                return false;

            _lastRevision = envelope.Revision;
            return true;
        }
    }

    /// <summary>
    /// Compact 12-byte StateDerived snapshot of an actor's persistent blood stain ("浴血" / body stain).
    /// Natural decay is derived locally from synchronized presentation clock deltas (0 steady-state bandwidth).
    /// </summary>
    public readonly struct ReplicatedBloodStainState : IEquatable<ReplicatedBloodStainState>
    {
        public const int WireBytes = 12;
        public const float Tier1UpperExclusive = 0.28f;
        public const float Tier2UpperExclusive = 0.65f;
        public const byte RecipeDefault = 0;
        public const byte RecipePlayer = 1;
        public const byte RecipeFullCoverage = 2;

        public uint PatternSeed { get; }
        public uint LastDepositClockMs { get; }
        public byte LoadQuantized { get; }
        public sbyte HitDirBiasQuantized { get; }
        public byte FluidId { get; }
        public byte RecipeId { get; }

        public ReplicatedBloodStainState(
            uint patternSeed,
            uint lastDepositClockMs,
            byte loadQuantized,
            sbyte hitDirBiasQuantized,
            byte fluidId,
            byte recipeId)
        {
            PatternSeed = patternSeed;
            LastDepositClockMs = lastDepositClockMs;
            LoadQuantized = loadQuantized;
            HitDirBiasQuantized = hitDirBiasQuantized;
            FluidId = fluidId;
            RecipeId = recipeId;
        }

        public static ReplicatedBloodStainState Cleared(uint clockMs = 0u, byte recipeId = RecipeDefault) =>
            new(0u, clockMs, 0, 0, 0, recipeId);

        public bool IsActive => LoadQuantized > 0;
        public float Load => DequantizeIntensity(LoadQuantized);
        public float HitDirBias => DequantizeHitDirBias(HitDirBiasQuantized);
        public int Tier => ComputeTier(Load);

        public static int ComputeTier(float intensity)
        {
            if (float.IsNaN(intensity) || float.IsInfinity(intensity) || intensity <= 0f)
                return 0;
            if (intensity < Tier1UpperExclusive)
                return 1;
            if (intensity < Tier2UpperExclusive)
                return 2;
            return 3;
        }

        /// <summary>
        /// Quantizes intensity in [0, 1] to 1 byte while strictly preserving BloodStainMask tier
        /// boundaries (0, 0.28, 0.65) so dequantized values never cross tiers.
        /// </summary>
        public static byte QuantizeIntensity(float intensity)
        {
            if (float.IsNaN(intensity) || float.IsInfinity(intensity) || intensity <= 0f)
                return 0;
            if (intensity >= 1f)
                return 255;

            int rounded = (int)Math.Round(intensity * 255.0, MidpointRounding.AwayFromZero);
            if (intensity < Tier1UpperExclusive)
                return (byte)Math.Clamp(rounded, 1, 71); // 71/255 = 0.27843 < 0.28
            if (intensity < Tier2UpperExclusive)
                return (byte)Math.Clamp(rounded, 72, 165); // 72/255 = 0.28235 >= 0.28, 165/255 = 0.64706 < 0.65
            return (byte)Math.Clamp(rounded, 166, 255); // 166/255 = 0.65098 >= 0.65
        }

        public static float DequantizeIntensity(byte quantized) => quantized / 255f;

        public static sbyte QuantizeHitDirBias(float bias)
        {
            if (float.IsNaN(bias) || float.IsInfinity(bias))
                return 0;
            float clamped = Math.Clamp(bias, -1f, 1f);
            return (sbyte)Math.Clamp((int)Math.Round(clamped * 127.0, MidpointRounding.AwayFromZero), -127, 127);
        }

        public static float DequantizeHitDirBias(sbyte quantized) => Math.Clamp(quantized / 127f, -1f, 1f);

        public static ReplicatedBloodStainState FromValues(
            uint patternSeed,
            uint lastDepositClockMs,
            float intensity,
            float hitDirBias,
            byte fluidId,
            byte recipeId)
        {
            byte q = QuantizeIntensity(intensity);
            if (q == 0)
                return Cleared(lastDepositClockMs, recipeId);
            return new ReplicatedBloodStainState(
                patternSeed == 0u ? 1u : patternSeed,
                lastDepositClockMs,
                q,
                QuantizeHitDirBias(hitDirBias),
                fluidId,
                recipeId);
        }

        public void WriteTo(byte[] buffer, int offset)
        {
            CompactVisualCodec.WriteUInt32(buffer, offset, PatternSeed);
            CompactVisualCodec.WriteUInt32(buffer, offset + 4, LastDepositClockMs);
            buffer[offset + 8] = LoadQuantized;
            buffer[offset + 9] = unchecked((byte)HitDirBiasQuantized);
            buffer[offset + 10] = FluidId;
            buffer[offset + 11] = RecipeId;
        }

        public static bool TryReadFrom(byte[] buffer, int offset, int count, out ReplicatedBloodStainState state)
        {
            state = default;
            if (buffer == null || offset < 0 || count < WireBytes || offset + WireBytes > buffer.Length)
                return false;
            state = new ReplicatedBloodStainState(
                CompactVisualCodec.ReadUInt32(buffer, offset),
                CompactVisualCodec.ReadUInt32(buffer, offset + 4),
                buffer[offset + 8],
                unchecked((sbyte)buffer[offset + 9]),
                buffer[offset + 10],
                buffer[offset + 11]);
            return true;
        }

        public bool Equals(ReplicatedBloodStainState other) =>
            PatternSeed == other.PatternSeed &&
            LastDepositClockMs == other.LastDepositClockMs &&
            LoadQuantized == other.LoadQuantized &&
            HitDirBiasQuantized == other.HitDirBiasQuantized &&
            FluidId == other.FluidId &&
            RecipeId == other.RecipeId;

        public override bool Equals(object obj) => obj is ReplicatedBloodStainState other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(PatternSeed, LastDepositClockMs, LoadQuantized, HitDirBiasQuantized, FluidId, RecipeId);
        public static bool operator ==(ReplicatedBloodStainState a, ReplicatedBloodStainState b) => a.Equals(b);
        public static bool operator !=(ReplicatedBloodStainState a, ReplicatedBloodStainState b) => !a.Equals(b);
    }

    public enum ReplicatedBloodWorldCueKind : byte
    {
        None = 0,
        HitSpray = 1,
        DeathBurst = 2,
        FloorPuddle = 3,
        WetZone = 4,
        IceShatter = 5
    }

    /// <summary>
    /// Exact 24-byte wire cue for transient room-relative blood world impacts, death bursts,
    /// floor puddles, wet zones, and one-shot shatter bursts.
    /// </summary>
    public readonly struct ReplicatedBloodWorldCue : IEquatable<ReplicatedBloodWorldCue>
    {
        public const int WireBytes = 24;
        public const float CoordinateScale = 64f;
        public const float MaxCoordinateMagnitude = 511.984375f; // 32767 / 64

        public uint EventId { get; }
        public uint Seed { get; }
        public short LocalX { get; }
        public short LocalY { get; }
        public short LocalZ { get; }
        public sbyte DirX { get; }
        public sbyte DirY { get; }
        public byte KindFlags { get; }
        public byte FluidId { get; }
        public byte PixelSizeXQ { get; }
        public byte PixelSizeYQ { get; }
        public short Param0 { get; }
        public ushort DurationTicks { get; }

        public ReplicatedBloodWorldCue(
            uint eventId,
            uint seed,
            short localX,
            short localY,
            short localZ,
            sbyte dirX,
            sbyte dirY,
            byte kindFlags,
            byte fluidId,
            byte pixelSizeXQ,
            byte pixelSizeYQ,
            short param0,
            ushort durationTicks)
        {
            EventId = eventId;
            Seed = seed;
            LocalX = localX;
            LocalY = localY;
            LocalZ = localZ;
            DirX = dirX;
            DirY = dirY;
            KindFlags = kindFlags;
            FluidId = fluidId;
            PixelSizeXQ = pixelSizeXQ;
            PixelSizeYQ = pixelSizeYQ;
            Param0 = param0;
            DurationTicks = durationTicks;
        }

        public ReplicatedBloodWorldCueKind Kind => (ReplicatedBloodWorldCueKind)(KindFlags & 0x0F);
        public byte SubFlags => (byte)((KindFlags >> 4) & 0x0F);
        public bool IsValid => EventId != 0u && Kind != ReplicatedBloodWorldCueKind.None;

        public float PositionX => LocalX / CoordinateScale;
        public float PositionY => LocalY / CoordinateScale;
        public float PositionZ => LocalZ / CoordinateScale;
        public float DirectionX => DirX / 127f;
        public float DirectionY => DirY / 127f;
        public float PixelSizeX => Math.Max(0.01f, PixelSizeXQ / 256f);
        public float PixelSizeY => Math.Max(0.01f, PixelSizeYQ / 256f);

        public static bool TryCreate(
            uint eventId,
            uint seed,
            ReplicatedBloodWorldCueKind kind,
            float localX,
            float localY,
            float localZ,
            float dirX,
            float dirY,
            byte fluidId,
            float pixelSizeX,
            float pixelSizeY,
            short param0,
            ushort durationTicks,
            out ReplicatedBloodWorldCue cue,
            byte subFlags = 0)
        {
            cue = default;
            if (eventId == 0u || kind == ReplicatedBloodWorldCueKind.None)
                return false;
            if (!TryQuantizeCoord(localX, out short qx) ||
                !TryQuantizeCoord(localY, out short qy) ||
                !TryQuantizeCoord(localZ, out short qz))
            {
                return false;
            }

            float lenSq = dirX * dirX + dirY * dirY;
            float nx = 0f, ny = 0f;
            if (float.IsFinite(lenSq) && lenSq > 1e-6f)
            {
                float inv = 1f / (float)Math.Sqrt(lenSq);
                nx = dirX * inv;
                ny = dirY * inv;
            }

            cue = new ReplicatedBloodWorldCue(
                eventId,
                seed == 0u ? 1u : seed,
                qx,
                qy,
                qz,
                QuantizeUnit(nx),
                QuantizeUnit(ny),
                (byte)(((subFlags & 0x0F) << 4) | ((byte)kind & 0x0F)),
                fluidId,
                QuantizePixelSize(pixelSizeX),
                QuantizePixelSize(pixelSizeY),
                param0,
                durationTicks);
            return true;
        }

        public static bool TryQuantizeCoord(float value, out short quantized)
        {
            quantized = 0;
            if (float.IsNaN(value) || float.IsInfinity(value) || Math.Abs(value) > MaxCoordinateMagnitude)
                return false;
            int scaled = (int)Math.Round(value * CoordinateScale, MidpointRounding.AwayFromZero);
            if (scaled < short.MinValue || scaled > short.MaxValue)
                return false;
            quantized = (short)scaled;
            return true;
        }

        private static sbyte QuantizeUnit(float v) =>
            (sbyte)Math.Clamp((int)Math.Round(Math.Clamp(v, -1f, 1f) * 127.0, MidpointRounding.AwayFromZero), -127, 127);

        private static byte QuantizePixelSize(float px)
        {
            if (float.IsNaN(px) || float.IsInfinity(px) || px <= 0f)
                return 16; // 1/16 world unit default
            return (byte)Math.Clamp((int)Math.Round(px * 256.0, MidpointRounding.AwayFromZero), 1, 255);
        }

        public void WriteTo(byte[] buffer, int offset)
        {
            CompactVisualCodec.WriteUInt32(buffer, offset, EventId);
            CompactVisualCodec.WriteUInt32(buffer, offset + 4, Seed);
            CompactVisualCodec.WriteInt16(buffer, offset + 8, LocalX);
            CompactVisualCodec.WriteInt16(buffer, offset + 10, LocalY);
            CompactVisualCodec.WriteInt16(buffer, offset + 12, LocalZ);
            buffer[offset + 14] = unchecked((byte)DirX);
            buffer[offset + 15] = unchecked((byte)DirY);
            buffer[offset + 16] = KindFlags;
            buffer[offset + 17] = FluidId;
            buffer[offset + 18] = PixelSizeXQ;
            buffer[offset + 19] = PixelSizeYQ;
            CompactVisualCodec.WriteInt16(buffer, offset + 20, Param0);
            CompactVisualCodec.WriteUInt16(buffer, offset + 22, DurationTicks);
        }

        public static bool TryReadFrom(byte[] buffer, int offset, int count, out ReplicatedBloodWorldCue cue)
        {
            cue = default;
            if (buffer == null || offset < 0 || count < WireBytes || offset + WireBytes > buffer.Length)
                return false;
            cue = new ReplicatedBloodWorldCue(
                CompactVisualCodec.ReadUInt32(buffer, offset),
                CompactVisualCodec.ReadUInt32(buffer, offset + 4),
                CompactVisualCodec.ReadInt16(buffer, offset + 8),
                CompactVisualCodec.ReadInt16(buffer, offset + 10),
                CompactVisualCodec.ReadInt16(buffer, offset + 12),
                unchecked((sbyte)buffer[offset + 14]),
                unchecked((sbyte)buffer[offset + 15]),
                buffer[offset + 16],
                buffer[offset + 17],
                buffer[offset + 18],
                buffer[offset + 19],
                CompactVisualCodec.ReadInt16(buffer, offset + 20),
                CompactVisualCodec.ReadUInt16(buffer, offset + 22));
            return cue.IsValid;
        }

        public bool Equals(ReplicatedBloodWorldCue other) =>
            EventId == other.EventId &&
            Seed == other.Seed &&
            LocalX == other.LocalX &&
            LocalY == other.LocalY &&
            LocalZ == other.LocalZ &&
            DirX == other.DirX &&
            DirY == other.DirY &&
            KindFlags == other.KindFlags &&
            FluidId == other.FluidId &&
            PixelSizeXQ == other.PixelSizeXQ &&
            PixelSizeYQ == other.PixelSizeYQ &&
            Param0 == other.Param0 &&
            DurationTicks == other.DurationTicks;

        public override bool Equals(object obj) => obj is ReplicatedBloodWorldCue other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(EventId, Seed, LocalX, LocalY, KindFlags, FluidId, Param0, DurationTicks);
    }

    /// <summary>
    /// Enforces per-observer BloodWorld bandwidth budget (20Hz * &lt;= 2 cues/batch + 20B batch header = &lt;= 1360 B/s),
    /// spatial coalescing of redundant sprays/puddles/wet-zones, and strict eviction priority so DeathBurst
    /// and IceShatter cues are never starved by cosmetic HitSpray floods.
    /// </summary>
    public sealed class BloodWorldCueBudgeter
    {
        public const int DefaultMaxCuesPerBatch = 2;
        public const int BatchHeaderBytes = 20;
        public const int DefaultBatchRateHz = 20;
        public const int MaxBytesPerSecondDefault = DefaultBatchRateHz * (BatchHeaderBytes + DefaultMaxCuesPerBatch * ReplicatedBloodWorldCue.WireBytes); // 1360 B/s

        private readonly List<ReplicatedBloodWorldCue> _pending = new(16);
        private readonly int _maxCuesPerBatch;
        private readonly float _coalesceCellUnits;

        public BloodWorldCueBudgeter(int maxCuesPerBatch = DefaultMaxCuesPerBatch, float coalesceCellUnits = 0.75f)
        {
            _maxCuesPerBatch = Math.Clamp(maxCuesPerBatch, 1, 8);
            _coalesceCellUnits = Math.Max(0.125f, coalesceCellUnits);
        }

        public int PendingCount => _pending.Count;
        public long TotalSubmitted { get; private set; }
        public long TotalCoalesced { get; private set; }
        public long TotalDroppedByBudget { get; private set; }
        public long TotalEmitted { get; private set; }

        public void Reset()
        {
            _pending.Clear();
            TotalSubmitted = TotalCoalesced = TotalDroppedByBudget = TotalEmitted = 0;
        }

        public void Enqueue(in ReplicatedBloodWorldCue cue)
        {
            if (!cue.IsValid)
                return;

            TotalSubmitted++;
            if (ShouldCoalesce(cue.Kind))
            {
                for (int i = 0; i < _pending.Count; i++)
                {
                    ReplicatedBloodWorldCue existing = _pending[i];
                    if (existing.Kind == cue.Kind &&
                        existing.FluidId == cue.FluidId &&
                        SameSpatialCell(existing, cue))
                    {
                        // Keep latest seed/direction in the same cell.
                        _pending[i] = cue;
                        TotalCoalesced++;
                        return;
                    }
                }
            }

            _pending.Add(cue);
        }

        /// <summary>
        /// Drains at most <c>maxCuesPerBatch</c> highest-priority cues for one 20Hz flush tick.
        /// Any remaining lower-priority cues beyond the carry-over cap are evicted by priority.
        /// </summary>
        public int DrainBatch(List<ReplicatedBloodWorldCue> output)
        {
            if (output == null)
                throw new ArgumentNullException(nameof(output));
            output.Clear();
            if (_pending.Count == 0)
                return 0;

            _pending.Sort(ComparePriorityDescending);
            int take = Math.Min(_maxCuesPerBatch, _pending.Count);
            for (int i = 0; i < take; i++)
                output.Add(_pending[i]);

            int remaining = _pending.Count - take;
            if (remaining > 0)
            {
                // Preserve high-priority bursts (DeathBurst/IceShatter) across one extra tick, evict low-priority surplus.
                int write = 0;
                for (int i = take; i < _pending.Count; i++)
                {
                    ReplicatedBloodWorldCue surplus = _pending[i];
                    if (GetPriority(surplus.Kind) >= 3 && write < _maxCuesPerBatch * 2)
                    {
                        _pending[write++] = surplus;
                    }
                    else
                    {
                        TotalDroppedByBudget++;
                    }
                }
                _pending.RemoveRange(write, _pending.Count - write);
            }
            else
            {
                _pending.Clear();
            }

            TotalEmitted += take;
            return take;
        }

        public static int EstimateBatchWireBytes(int cueCount) =>
            cueCount <= 0 ? 0 : BatchHeaderBytes + cueCount * ReplicatedBloodWorldCue.WireBytes;

        private static bool ShouldCoalesce(ReplicatedBloodWorldCueKind kind) =>
            kind == ReplicatedBloodWorldCueKind.HitSpray ||
            kind == ReplicatedBloodWorldCueKind.FloorPuddle ||
            kind == ReplicatedBloodWorldCueKind.WetZone;

        private bool SameSpatialCell(in ReplicatedBloodWorldCue a, in ReplicatedBloodWorldCue b)
        {
            int ax = (int)Math.Floor(a.PositionX / _coalesceCellUnits);
            int ay = (int)Math.Floor(a.PositionY / _coalesceCellUnits);
            int bx = (int)Math.Floor(b.PositionX / _coalesceCellUnits);
            int by = (int)Math.Floor(b.PositionY / _coalesceCellUnits);
            return ax == bx && ay == by;
        }

        private static int GetPriority(ReplicatedBloodWorldCueKind kind) => kind switch
        {
            ReplicatedBloodWorldCueKind.DeathBurst => 4,
            ReplicatedBloodWorldCueKind.IceShatter => 3,
            ReplicatedBloodWorldCueKind.WetZone => 2,
            ReplicatedBloodWorldCueKind.FloorPuddle => 1,
            _ => 0
        };

        private static int ComparePriorityDescending(ReplicatedBloodWorldCue a, ReplicatedBloodWorldCue b)
        {
            int cmp = GetPriority(b.Kind).CompareTo(GetPriority(a.Kind));
            return cmp != 0 ? cmp : a.EventId.CompareTo(b.EventId);
        }
    }

    /// <summary>
    /// Compact 24-byte persistent room floor blood puddle snapshot included in reconnect baselines
    /// (bounded to 8 main puddles per room).
    /// </summary>
    public readonly struct ReplicatedBloodFloorResidueState : IEquatable<ReplicatedBloodFloorResidueState>
    {
        public const int WireBytes = 24;
        public const int MaxPerRoom = 8;

        public uint LocalId { get; }
        public uint Seed { get; }
        public short LocalX { get; }
        public short LocalY { get; }
        public short LocalZ { get; }
        public sbyte NormalX { get; }
        public sbyte NormalY { get; }
        public byte FluidId { get; }
        public byte SizeXQ { get; }
        public byte SizeYQ { get; }
        public byte PixelSizeQ { get; }
        public ushort AgeDeciSeconds { get; }
        public ushort HoldDeciSeconds { get; }
        public ushort FadeDeciSeconds { get; }

        public ReplicatedBloodFloorResidueState(
            uint localId,
            uint seed,
            short localX,
            short localY,
            short localZ,
            sbyte normalX,
            sbyte normalY,
            byte fluidId,
            byte sizeXQ,
            byte sizeYQ,
            byte pixelSizeQ,
            ushort ageDeciSeconds,
            ushort holdDeciSeconds,
            ushort fadeDeciSeconds)
        {
            LocalId = localId;
            Seed = seed;
            LocalX = localX;
            LocalY = localY;
            LocalZ = localZ;
            NormalX = normalX;
            NormalY = normalY;
            FluidId = fluidId;
            SizeXQ = sizeXQ;
            SizeYQ = sizeYQ;
            PixelSizeQ = pixelSizeQ;
            AgeDeciSeconds = ageDeciSeconds;
            HoldDeciSeconds = holdDeciSeconds;
            FadeDeciSeconds = fadeDeciSeconds;
        }

        public bool IsValid => LocalId != 0u && HoldDeciSeconds > 0 && FadeDeciSeconds > 0 && AgeDeciSeconds < HoldDeciSeconds + FadeDeciSeconds;
        public float PositionX => LocalX / ReplicatedBloodWorldCue.CoordinateScale;
        public float PositionY => LocalY / ReplicatedBloodWorldCue.CoordinateScale;
        public float PositionZ => LocalZ / ReplicatedBloodWorldCue.CoordinateScale;
        public float NormalUnitX => NormalX / 127f;
        public float NormalUnitY => NormalY / 127f;
        public float SizeX => Math.Max(0.1f, SizeXQ / 32f);
        public float SizeY => Math.Max(0.1f, SizeYQ / 32f);
        public float PixelSize => Math.Max(0.01f, PixelSizeQ / 256f);
        public float AgeSeconds => AgeDeciSeconds * 0.1f;
        public float HoldSeconds => HoldDeciSeconds * 0.1f;
        public float FadeSeconds => FadeDeciSeconds * 0.1f;

        public static bool TryCreate(
            uint localId,
            uint seed,
            float localX,
            float localY,
            float localZ,
            float normalX,
            float normalY,
            byte fluidId,
            float sizeX,
            float sizeY,
            float pixelSize,
            float ageSeconds,
            float holdSeconds,
            float fadeSeconds,
            out ReplicatedBloodFloorResidueState state)
        {
            state = default;
            if (localId == 0u ||
                !ReplicatedBloodWorldCue.TryQuantizeCoord(localX, out short qx) ||
                !ReplicatedBloodWorldCue.TryQuantizeCoord(localY, out short qy) ||
                !ReplicatedBloodWorldCue.TryQuantizeCoord(localZ, out short qz) ||
                !float.IsFinite(ageSeconds) || ageSeconds < 0f ||
                !float.IsFinite(holdSeconds) || holdSeconds <= 0f ||
                !float.IsFinite(fadeSeconds) || fadeSeconds <= 0.05f ||
                ageSeconds >= holdSeconds + fadeSeconds)
            {
                return false;
            }

            float nLen = (float)Math.Sqrt(normalX * normalX + normalY * normalY);
            float nx = nLen > 1e-4f ? normalX / nLen : 0f;
            float ny = nLen > 1e-4f ? normalY / nLen : 1f;

            state = new ReplicatedBloodFloorResidueState(
                localId,
                seed == 0u ? 1u : seed,
                qx,
                qy,
                qz,
                (sbyte)Math.Clamp((int)Math.Round(nx * 127.0), -127, 127),
                (sbyte)Math.Clamp((int)Math.Round(ny * 127.0), -127, 127),
                fluidId,
                (byte)Math.Clamp((int)Math.Round(Math.Clamp(sizeX, 0.1f, 7.9f) * 32.0), 1, 255),
                (byte)Math.Clamp((int)Math.Round(Math.Clamp(sizeY, 0.1f, 7.9f) * 32.0), 1, 255),
                (byte)Math.Clamp((int)Math.Round(Math.Clamp(pixelSize, 0.01f, 0.99f) * 256.0), 1, 255),
                (ushort)Math.Clamp((int)Math.Round(ageSeconds * 10.0), 0, ushort.MaxValue),
                (ushort)Math.Clamp((int)Math.Round(holdSeconds * 10.0), 1, ushort.MaxValue),
                (ushort)Math.Clamp((int)Math.Round(fadeSeconds * 10.0), 1, ushort.MaxValue));
            return state.IsValid;
        }

        public void WriteTo(byte[] buffer, int offset)
        {
            CompactVisualCodec.WriteUInt32(buffer, offset, LocalId);
            CompactVisualCodec.WriteUInt32(buffer, offset + 4, Seed);
            CompactVisualCodec.WriteInt16(buffer, offset + 8, LocalX);
            CompactVisualCodec.WriteInt16(buffer, offset + 10, LocalY);
            CompactVisualCodec.WriteInt16(buffer, offset + 12, LocalZ);
            buffer[offset + 14] = unchecked((byte)NormalX);
            buffer[offset + 15] = unchecked((byte)NormalY);
            buffer[offset + 16] = FluidId;
            buffer[offset + 17] = SizeXQ;
            buffer[offset + 18] = SizeYQ;
            buffer[offset + 19] = PixelSizeQ;
            CompactVisualCodec.WriteUInt16(buffer, offset + 20, AgeDeciSeconds);
            // Pack Hold (10 bits, up to 102.3s) + Fade (6 bits, up to 6.3s) into 2 bytes to stay at exact 24B.
            ushort packedLife = (ushort)(((Math.Min((int)HoldDeciSeconds, 1023) & 0x3FF) << 6) | (Math.Min((int)FadeDeciSeconds, 63) & 0x3F));
            CompactVisualCodec.WriteUInt16(buffer, offset + 22, packedLife);
        }

        public static bool TryReadFrom(byte[] buffer, int offset, int count, out ReplicatedBloodFloorResidueState state)
        {
            state = default;
            if (buffer == null || offset < 0 || count < WireBytes || offset + WireBytes > buffer.Length)
                return false;
            ushort packedLife = CompactVisualCodec.ReadUInt16(buffer, offset + 22);
            ushort holdDs = (ushort)((packedLife >> 6) & 0x3FF);
            ushort fadeDs = (ushort)(packedLife & 0x3F);
            state = new ReplicatedBloodFloorResidueState(
                CompactVisualCodec.ReadUInt32(buffer, offset),
                CompactVisualCodec.ReadUInt32(buffer, offset + 4),
                CompactVisualCodec.ReadInt16(buffer, offset + 8),
                CompactVisualCodec.ReadInt16(buffer, offset + 10),
                CompactVisualCodec.ReadInt16(buffer, offset + 12),
                unchecked((sbyte)buffer[offset + 14]),
                unchecked((sbyte)buffer[offset + 15]),
                buffer[offset + 16],
                buffer[offset + 17],
                buffer[offset + 18],
                buffer[offset + 19],
                CompactVisualCodec.ReadUInt16(buffer, offset + 20),
                holdDs,
                fadeDs);
            return state.IsValid;
        }

        public bool Equals(ReplicatedBloodFloorResidueState other) =>
            LocalId == other.LocalId &&
            Seed == other.Seed &&
            LocalX == other.LocalX &&
            LocalY == other.LocalY &&
            LocalZ == other.LocalZ &&
            NormalX == other.NormalX &&
            NormalY == other.NormalY &&
            FluidId == other.FluidId &&
            SizeXQ == other.SizeXQ &&
            SizeYQ == other.SizeYQ &&
            PixelSizeQ == other.PixelSizeQ &&
            AgeDeciSeconds == other.AgeDeciSeconds &&
            HoldDeciSeconds == other.HoldDeciSeconds &&
            FadeDeciSeconds == other.FadeDeciSeconds;

        public override bool Equals(object obj) => obj is ReplicatedBloodFloorResidueState other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(LocalId, Seed, LocalX, LocalY, FluidId, AgeDeciSeconds);
    }

    /// <summary>
    /// Host-side bounded ledger (max 8 active floor blood puddles per room) producing reconnect baselines
    /// with accurate remaining lifetimes.
    /// </summary>
    public sealed class ReplicatedFloorResidueLedger
    {
        private struct Entry
        {
            public uint LocalId;
            public uint Seed;
            public float LocalX, LocalY, LocalZ;
            public float NormalX, NormalY;
            public byte FluidId;
            public float SizeX, SizeY, PixelSize;
            public double CreatedAtSeconds;
            public float HoldSeconds, FadeSeconds;
        }

        private readonly List<Entry> _entries = new(ReplicatedBloodFloorResidueState.MaxPerRoom);
        private uint _nextLocalId = 1u;

        public int Count => _entries.Count;

        public void Clear()
        {
            _entries.Clear();
            _nextLocalId = 1u;
        }

        public uint RecordPuddle(
            double nowSeconds,
            uint seed,
            float localX,
            float localY,
            float localZ,
            float normalX,
            float normalY,
            byte fluidId,
            float sizeX,
            float sizeY,
            float pixelSize,
            float holdSeconds = 12f,
            float fadeSeconds = 2.8f)
        {
            PruneExpired(nowSeconds);
            // Coalesce with an existing puddle of same fluid within 0.85 world units.
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (e.FluidId == fluidId &&
                    Math.Abs(e.LocalX - localX) <= 0.85f &&
                    Math.Abs(e.LocalY - localY) <= 0.45f)
                {
                    e.CreatedAtSeconds = nowSeconds;
                    e.SizeX = Math.Max(e.SizeX, sizeX);
                    e.SizeY = Math.Max(e.SizeY, sizeY);
                    e.HoldSeconds = Math.Max(e.HoldSeconds, holdSeconds);
                    _entries[i] = e;
                    return e.LocalId;
                }
            }

            if (_entries.Count >= ReplicatedBloodFloorResidueState.MaxPerRoom)
                _entries.RemoveAt(0);

            uint id = _nextLocalId++;
            if (id == 0u) id = _nextLocalId++;
            _entries.Add(new Entry
            {
                LocalId = id,
                Seed = seed == 0u ? id : seed,
                LocalX = localX,
                LocalY = localY,
                LocalZ = localZ,
                NormalX = normalX,
                NormalY = normalY,
                FluidId = fluidId,
                SizeX = sizeX,
                SizeY = sizeY,
                PixelSize = pixelSize,
                CreatedAtSeconds = nowSeconds,
                HoldSeconds = holdSeconds,
                FadeSeconds = fadeSeconds
            });
            return id;
        }

        public void CaptureBaseline(double nowSeconds, List<ReplicatedBloodFloorResidueState> output)
        {
            if (output == null)
                throw new ArgumentNullException(nameof(output));
            output.Clear();
            PruneExpired(nowSeconds);
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                float age = (float)Math.Max(0.0, nowSeconds - e.CreatedAtSeconds);
                if (ReplicatedBloodFloorResidueState.TryCreate(
                        e.LocalId, e.Seed, e.LocalX, e.LocalY, e.LocalZ,
                        e.NormalX, e.NormalY, e.FluidId, e.SizeX, e.SizeY, e.PixelSize,
                        age, e.HoldSeconds, e.FadeSeconds, out var state))
                {
                    output.Add(state);
                }
            }
        }

        private void PruneExpired(double nowSeconds)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry e = _entries[i];
                if (nowSeconds - e.CreatedAtSeconds >= e.HoldSeconds + e.FadeSeconds)
                    _entries.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Packed 2-byte slot for one active <c>ZeroEngine.Render.BodyVisualKind</c> (0..9).
    /// Layout: low 8 bits Intensity (0..4), bits 8..13 AppearancePresetId (0..63), bit 14 IncludeWeapons, bit 15 SmallParticles.
    /// </summary>
    public readonly struct ReplicatedBodyVisualSlot : IEquatable<ReplicatedBodyVisualSlot>
    {
        public const float MaxIntensity = 4f;
        public ushort Packed { get; }

        public ReplicatedBodyVisualSlot(ushort packed)
        {
            Packed = packed;
        }

        public static ReplicatedBodyVisualSlot Create(
            float intensity,
            byte appearancePresetId,
            bool includeWeapons,
            bool smallParticles)
        {
            byte qIntensity = QuantizeIntensity(intensity);
            int preset = appearancePresetId & 0x3F;
            ushort packed = (ushort)(
                qIntensity |
                (preset << 8) |
                (includeWeapons ? (1 << 14) : 0) |
                (smallParticles ? (1 << 15) : 0));
            return new ReplicatedBodyVisualSlot(packed);
        }

        public byte IntensityQuantized => (byte)(Packed & 0xFF);
        public float Intensity => (IntensityQuantized / 255f) * MaxIntensity;
        public byte AppearancePresetId => (byte)((Packed >> 8) & 0x3F);
        public bool IncludeWeapons => (Packed & (1 << 14)) != 0;
        public bool SmallParticles => (Packed & (1 << 15)) != 0;

        public static byte QuantizeIntensity(float intensity)
        {
            if (float.IsNaN(intensity) || float.IsInfinity(intensity) || intensity <= 0f)
                return 0;
            float clamped = Math.Clamp(intensity, 0f, MaxIntensity);
            int rounded = (int)Math.Round((clamped / MaxIntensity) * 255.0, MidpointRounding.AwayFromZero);
            return (byte)Math.Clamp(rounded, 1, 255);
        }

        public bool Equals(ReplicatedBodyVisualSlot other) => Packed == other.Packed;
        public override bool Equals(object obj) => obj is ReplicatedBodyVisualSlot other && Equals(other);
        public override int GetHashCode() => Packed.GetHashCode();
        public static bool operator ==(ReplicatedBodyVisualSlot a, ReplicatedBodyVisualSlot b) => a.Packed == b.Packed;
        public static bool operator !=(ReplicatedBodyVisualSlot a, ReplicatedBodyVisualSlot b) => a.Packed != b.Packed;
    }

    /// <summary>
    /// Compact 2..22 byte full 10-bit state snapshot covering all 10 <c>BodyVisualKind</c> values
    /// (ShadowPulse..FrozenSolid) without lossy Top-K eviction.
    /// </summary>
    public readonly struct ReplicatedBodyVisualState : IEquatable<ReplicatedBodyVisualState>
    {
        public const int KindCount = 10;
        public const ushort ValidKindMask = (1 << KindCount) - 1; // 0x03FF
        public const int MinWireBytes = 2;
        public const int MaxWireBytes = 2 + KindCount * 2; // 22B

        public ushort ActiveMask { get; }
        private readonly ushort _s0, _s1, _s2, _s3, _s4, _s5, _s6, _s7, _s8, _s9;

        public ReplicatedBodyVisualState(
            ushort activeMask,
            ushort s0 = 0, ushort s1 = 0, ushort s2 = 0, ushort s3 = 0, ushort s4 = 0,
            ushort s5 = 0, ushort s6 = 0, ushort s7 = 0, ushort s8 = 0, ushort s9 = 0)
        {
            ActiveMask = (ushort)(activeMask & ValidKindMask);
            _s0 = (ActiveMask & (1 << 0)) != 0 ? s0 : (ushort)0;
            _s1 = (ActiveMask & (1 << 1)) != 0 ? s1 : (ushort)0;
            _s2 = (ActiveMask & (1 << 2)) != 0 ? s2 : (ushort)0;
            _s3 = (ActiveMask & (1 << 3)) != 0 ? s3 : (ushort)0;
            _s4 = (ActiveMask & (1 << 4)) != 0 ? s4 : (ushort)0;
            _s5 = (ActiveMask & (1 << 5)) != 0 ? s5 : (ushort)0;
            _s6 = (ActiveMask & (1 << 6)) != 0 ? s6 : (ushort)0;
            _s7 = (ActiveMask & (1 << 7)) != 0 ? s7 : (ushort)0;
            _s8 = (ActiveMask & (1 << 8)) != 0 ? s8 : (ushort)0;
            _s9 = (ActiveMask & (1 << 9)) != 0 ? s9 : (ushort)0;
        }

        public bool IsEmpty => ActiveMask == 0;

        public bool HasKind(int kindIndex) =>
            kindIndex >= 0 && kindIndex < KindCount && (ActiveMask & (1 << kindIndex)) != 0;

        public bool TryGetSlot(int kindIndex, out ReplicatedBodyVisualSlot slot)
        {
            if (!HasKind(kindIndex))
            {
                slot = default;
                return false;
            }
            ushort raw = kindIndex switch
            {
                0 => _s0,
                1 => _s1,
                2 => _s2,
                3 => _s3,
                4 => _s4,
                5 => _s5,
                6 => _s6,
                7 => _s7,
                8 => _s8,
                9 => _s9,
                _ => 0
            };
            slot = new ReplicatedBodyVisualSlot(raw);
            return true;
        }

        public int ActiveCount
        {
            get
            {
                int count = 0;
                ushort m = ActiveMask;
                while (m != 0)
                {
                    m &= (ushort)(m - 1);
                    count++;
                }
                return count;
            }
        }

        public int WireByteLength => 2 + ActiveCount * 2;

        public int WriteTo(byte[] buffer, int offset)
        {
            CompactVisualCodec.WriteUInt16(buffer, offset, ActiveMask);
            int pos = offset + 2;
            for (int kind = 0; kind < KindCount; kind++)
            {
                if (!TryGetSlot(kind, out ReplicatedBodyVisualSlot slot))
                    continue;
                CompactVisualCodec.WriteUInt16(buffer, pos, slot.Packed);
                pos += 2;
            }
            return pos - offset;
        }

        public static bool TryReadFrom(byte[] buffer, int offset, int count, out ReplicatedBodyVisualState state, out int bytesRead)
        {
            state = default;
            bytesRead = 0;
            if (buffer == null || offset < 0 || count < 2 || offset + 2 > buffer.Length)
                return false;

            ushort rawMask = CompactVisualCodec.ReadUInt16(buffer, offset);
            if ((rawMask & ~ValidKindMask) != 0)
                return false;

            int active = 0;
            for (int k = 0; k < KindCount; k++)
                if ((rawMask & (1 << k)) != 0) active++;

            int needed = 2 + active * 2;
            if (count < needed || offset + needed > buffer.Length)
                return false;

            Span<ushort> slots = stackalloc ushort[KindCount];
            int pos = offset + 2;
            for (int k = 0; k < KindCount; k++)
            {
                if ((rawMask & (1 << k)) == 0) continue;
                slots[k] = CompactVisualCodec.ReadUInt16(buffer, pos);
                pos += 2;
            }

            state = new ReplicatedBodyVisualState(
                rawMask,
                slots[0], slots[1], slots[2], slots[3], slots[4],
                slots[5], slots[6], slots[7], slots[8], slots[9]);
            bytesRead = needed;
            return true;
        }

        public bool Equals(ReplicatedBodyVisualState other) =>
            ActiveMask == other.ActiveMask &&
            _s0 == other._s0 && _s1 == other._s1 && _s2 == other._s2 && _s3 == other._s3 && _s4 == other._s4 &&
            _s5 == other._s5 && _s6 == other._s6 && _s7 == other._s7 && _s8 == other._s8 && _s9 == other._s9;

        public override bool Equals(object obj) => obj is ReplicatedBodyVisualState other && Equals(other);
        public override int GetHashCode()
        {
            var hc = new HashCode();
            hc.Add(ActiveMask);
            hc.Add(_s0); hc.Add(_s1); hc.Add(_s2); hc.Add(_s3); hc.Add(_s4);
            hc.Add(_s5); hc.Add(_s6); hc.Add(_s7); hc.Add(_s8); hc.Add(_s9);
            return hc.ToHashCode();
        }
        public static bool operator ==(ReplicatedBodyVisualState a, ReplicatedBodyVisualState b) => a.Equals(b);
        public static bool operator !=(ReplicatedBodyVisualState a, ReplicatedBodyVisualState b) => !a.Equals(b);
    }

    /// <summary>
    /// Host-side multi-source aggregator matching <c>ZeroEngine.Render.BodyVisualHost</c> merge semantics:
    /// per-kind highest intensity wins, ties break to latest-added source, IncludeWeapons and SmallParticles OR across sources,
    /// and removing a stronger source restores any remaining weaker source cleanly.
    /// </summary>
    public sealed class BodyVisualSourceSet
    {
        private struct SourceEntry
        {
            public uint Token;
            public int KindIndex;
            public float Intensity;
            public byte AppearancePresetId;
            public bool IncludeWeapons;
            public bool SmallParticles;
            public long InsertionOrder;
        }

        private readonly List<SourceEntry> _sources = new(8);
        private uint _nextToken = 1u;
        private long _nextOrder = 1L;

        public int SourceCount => _sources.Count;

        public uint Add(
            int kindIndex,
            float intensity,
            byte appearancePresetId = 0,
            bool includeWeapons = false,
            bool smallParticles = false)
        {
            if (kindIndex < 0 || kindIndex >= ReplicatedBodyVisualState.KindCount)
                throw new ArgumentOutOfRangeException(nameof(kindIndex));
            uint token = _nextToken++;
            if (token == 0u) token = _nextToken++;
            _sources.Add(new SourceEntry
            {
                Token = token,
                KindIndex = kindIndex,
                Intensity = float.IsFinite(intensity) ? Math.Clamp(intensity, 0f, ReplicatedBodyVisualSlot.MaxIntensity) : 0f,
                AppearancePresetId = (byte)(appearancePresetId & 0x3F),
                IncludeWeapons = includeWeapons,
                SmallParticles = smallParticles,
                InsertionOrder = _nextOrder++
            });
            return token;
        }

        public bool Remove(uint token)
        {
            if (token == 0u) return false;
            for (int i = 0; i < _sources.Count; i++)
            {
                if (_sources[i].Token == token)
                {
                    _sources.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public void Clear() => _sources.Clear();

        public ReplicatedBodyVisualState BuildSnapshot()
        {
            if (_sources.Count == 0)
                return default;

            ushort mask = 0;
            Span<ushort> packed = stackalloc ushort[ReplicatedBodyVisualState.KindCount];

            for (int kind = 0; kind < ReplicatedBodyVisualState.KindCount; kind++)
            {
                bool found = false;
                float bestIntensity = -1f;
                long bestOrder = -1L;
                byte bestPreset = 0;
                bool anyWeapons = false;
                bool anyParticles = false;

                for (int i = 0; i < _sources.Count; i++)
                {
                    SourceEntry s = _sources[i];
                    if (s.KindIndex != kind) continue;
                    anyWeapons |= s.IncludeWeapons;
                    anyParticles |= s.SmallParticles;

                    if (!found ||
                        s.Intensity > bestIntensity ||
                        (s.Intensity == bestIntensity && s.InsertionOrder > bestOrder))
                    {
                        found = true;
                        bestIntensity = s.Intensity;
                        bestOrder = s.InsertionOrder;
                        bestPreset = s.AppearancePresetId;
                    }
                }

                if (!found) continue;
                mask |= (ushort)(1 << kind);
                packed[kind] = ReplicatedBodyVisualSlot.Create(bestIntensity, bestPreset, anyWeapons, anyParticles).Packed;
            }

            return new ReplicatedBodyVisualState(
                mask,
                packed[0], packed[1], packed[2], packed[3], packed[4],
                packed[5], packed[6], packed[7], packed[8], packed[9]);
        }
    }

    public enum ReplicatedWeaponBloodStage : byte
    {
        Off = 0,
        Gathering = 1,
        Coated = 2,
        Dispersing = 3
    }

    /// <summary>
    /// Optional 1-byte StateDerived weapon blood formation state (used only when action state alone cannot
    /// distinguish multiple coating stages).
    /// </summary>
    public readonly struct ReplicatedWeaponBloodState : IEquatable<ReplicatedWeaponBloodState>
    {
        public byte Encoded { get; }

        public ReplicatedWeaponBloodState(byte encoded)
        {
            Encoded = encoded;
        }

        public static ReplicatedWeaponBloodState Create(ReplicatedWeaponBloodStage stage, byte presetId = 0) =>
            new((byte)(((presetId & 0x3F) << 2) | ((byte)stage & 0x03)));

        public ReplicatedWeaponBloodStage Stage => (ReplicatedWeaponBloodStage)(Encoded & 0x03);
        public byte PresetId => (byte)((Encoded >> 2) & 0x3F);
        public bool IsActive => Stage != ReplicatedWeaponBloodStage.Off;

        public bool Equals(ReplicatedWeaponBloodState other) => Encoded == other.Encoded;
        public override bool Equals(object obj) => obj is ReplicatedWeaponBloodState other && Equals(other);
        public override int GetHashCode() => Encoded.GetHashCode();
        public static bool operator ==(ReplicatedWeaponBloodState a, ReplicatedWeaponBloodState b) => a.Encoded == b.Encoded;
        public static bool operator !=(ReplicatedWeaponBloodState a, ReplicatedWeaponBloodState b) => a.Encoded != b.Encoded;
    }

    /// <summary>
    /// Compact 4-byte trigger cue for independent afterimage bursts or timed trail windows.
    /// Ordinary dash/skill/weapon afterimages derive locally at 0 extra bytes from synced action state.
    /// </summary>
    public readonly struct ReplicatedAfterImageCue : IEquatable<ReplicatedAfterImageCue>
    {
        public const int WireBytes = 4;
        public const byte SourceBody = 1 << 0;
        public const byte SourceWeapon = 1 << 1;

        public byte PresetId { get; }
        public byte SourceMask { get; }
        public ushort DurationTicks { get; }

        public ReplicatedAfterImageCue(byte presetId, byte sourceMask, ushort durationTicks)
        {
            PresetId = presetId;
            SourceMask = sourceMask;
            DurationTicks = durationTicks;
        }

        public bool IsValid => SourceMask != 0 && DurationTicks > 0;

        public void WriteTo(byte[] buffer, int offset)
        {
            buffer[offset] = PresetId;
            buffer[offset + 1] = SourceMask;
            CompactVisualCodec.WriteUInt16(buffer, offset + 2, DurationTicks);
        }

        public static bool TryReadFrom(byte[] buffer, int offset, int count, out ReplicatedAfterImageCue cue)
        {
            cue = default;
            if (buffer == null || offset < 0 || count < WireBytes || offset + WireBytes > buffer.Length)
                return false;
            cue = new ReplicatedAfterImageCue(
                buffer[offset],
                buffer[offset + 1],
                CompactVisualCodec.ReadUInt16(buffer, offset + 2));
            return true;
        }

        public bool Equals(ReplicatedAfterImageCue other) =>
            PresetId == other.PresetId && SourceMask == other.SourceMask && DurationTicks == other.DurationTicks;
        public override bool Equals(object obj) => obj is ReplicatedAfterImageCue other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(PresetId, SourceMask, DurationTicks);
    }

    public enum ReplicatedOutlineTarget : byte
    {
        Body = 0,
        Weapon = 1
    }

    /// <summary>
    /// Compact 2-byte silhouette/super-armor outline state covering body and active weapon.
    /// Style 0 means off; visual color, pixel width, and lighting resolve from a local catalog.
    /// </summary>
    public readonly struct ReplicatedOutlineState : IEquatable<ReplicatedOutlineState>
    {
        public const int WireBytes = 2;
        public byte BodyStyleId { get; }
        public byte WeaponStyleId { get; }

        public ReplicatedOutlineState(byte bodyStyleId, byte weaponStyleId)
        {
            BodyStyleId = bodyStyleId;
            WeaponStyleId = weaponStyleId;
        }

        public bool IsEmpty => BodyStyleId == 0 && WeaponStyleId == 0;

        public void WriteTo(byte[] buffer, int offset)
        {
            buffer[offset] = BodyStyleId;
            buffer[offset + 1] = WeaponStyleId;
        }

        public static bool TryReadFrom(byte[] buffer, int offset, int count, out ReplicatedOutlineState state)
        {
            state = default;
            if (buffer == null || offset < 0 || count < WireBytes || offset + WireBytes > buffer.Length)
                return false;
            state = new ReplicatedOutlineState(buffer[offset], buffer[offset + 1]);
            return true;
        }

        public bool Equals(ReplicatedOutlineState other) =>
            BodyStyleId == other.BodyStyleId && WeaponStyleId == other.WeaponStyleId;
        public override bool Equals(object obj) => obj is ReplicatedOutlineState other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(BodyStyleId, WeaponStyleId);
        public static bool operator ==(ReplicatedOutlineState a, ReplicatedOutlineState b) => a.Equals(b);
        public static bool operator !=(ReplicatedOutlineState a, ReplicatedOutlineState b) => !a.Equals(b);
    }

    /// <summary>
    /// Priority-ordered multi-source outline arbiter so combat systems (player SuperArmor, enemy SuperArmor,
    /// Sniper weapon emphasis, decor) never clobber each other on clear and automatically restore the next
    /// highest-priority active outline.
    /// </summary>
    public sealed class ReplicatedOutlineArbiter
    {
        private struct Entry
        {
            public uint Token;
            public ReplicatedOutlineTarget Target;
            public byte StyleId;
            public int Priority;
            public long Order;
        }

        private readonly List<Entry> _entries = new(4);
        private uint _nextToken = 1u;
        private long _nextOrder = 1L;

        public int ActiveSourceCount => _entries.Count;

        public uint Acquire(ReplicatedOutlineTarget target, byte styleId, int priority)
        {
            if (styleId == 0)
                return 0u;
            uint token = _nextToken++;
            if (token == 0u) token = _nextToken++;
            _entries.Add(new Entry
            {
                Token = token,
                Target = target,
                StyleId = styleId,
                Priority = priority,
                Order = _nextOrder++
            });
            return token;
        }

        public bool Release(uint token)
        {
            if (token == 0u) return false;
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].Token == token)
                {
                    _entries.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public void Clear() => _entries.Clear();

        public ReplicatedOutlineState Resolve() =>
            new(ResolveTarget(ReplicatedOutlineTarget.Body), ResolveTarget(ReplicatedOutlineTarget.Weapon));

        private byte ResolveTarget(ReplicatedOutlineTarget target)
        {
            byte bestStyle = 0;
            int bestPriority = int.MinValue;
            long bestOrder = -1L;

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (e.Target != target) continue;
                if (bestStyle == 0 ||
                    e.Priority > bestPriority ||
                    (e.Priority == bestPriority && e.Order > bestOrder))
                {
                    bestStyle = e.StyleId;
                    bestPriority = e.Priority;
                    bestOrder = e.Order;
                }
            }

            return bestStyle;
        }
    }

    /// <summary>
    /// Little-endian binary encoding helpers for compact visual wire structs and batches.
    /// </summary>
    public static class CompactVisualCodec
    {
        public static void WriteUInt16(byte[] buf, int offset, ushort value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        }

        public static ushort ReadUInt16(byte[] buf, int offset) =>
            (ushort)(buf[offset] | (buf[offset + 1] << 8));

        public static void WriteInt16(byte[] buf, int offset, short value) =>
            WriteUInt16(buf, offset, unchecked((ushort)value));

        public static short ReadInt16(byte[] buf, int offset) =>
            unchecked((short)ReadUInt16(buf, offset));

        public static void WriteUInt32(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        public static uint ReadUInt32(byte[] buf, int offset) =>
            (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));

        public static byte[] EncodeBloodWorldBatch(IReadOnlyList<ReplicatedBloodWorldCue> cues)
        {
            if (cues == null || cues.Count == 0)
                return Array.Empty<byte>();
            int count = Math.Min(cues.Count, byte.MaxValue);
            var payload = new byte[1 + count * ReplicatedBloodWorldCue.WireBytes];
            payload[0] = (byte)count;
            for (int i = 0; i < count; i++)
                cues[i].WriteTo(payload, 1 + i * ReplicatedBloodWorldCue.WireBytes);
            return payload;
        }

        public static bool TryDecodeBloodWorldBatch(byte[] payload, List<ReplicatedBloodWorldCue> output)
        {
            if (output == null)
                throw new ArgumentNullException(nameof(output));
            output.Clear();
            if (payload == null || payload.Length == 0)
                return true;

            int count = payload[0];
            int expected = 1 + count * ReplicatedBloodWorldCue.WireBytes;
            if (payload.Length != expected)
                return false;

            for (int i = 0; i < count; i++)
            {
                if (!ReplicatedBloodWorldCue.TryReadFrom(payload, 1 + i * ReplicatedBloodWorldCue.WireBytes, ReplicatedBloodWorldCue.WireBytes, out var cue))
                {
                    output.Clear();
                    return false;
                }
                output.Add(cue);
            }
            return true;
        }

        public static byte[] EncodeFloorResidueBaseline(IReadOnlyList<ReplicatedBloodFloorResidueState> residues)
        {
            if (residues == null || residues.Count == 0)
                return Array.Empty<byte>();
            int count = Math.Min(residues.Count, ReplicatedBloodFloorResidueState.MaxPerRoom);
            var payload = new byte[1 + count * ReplicatedBloodFloorResidueState.WireBytes];
            payload[0] = (byte)count;
            for (int i = 0; i < count; i++)
                residues[i].WriteTo(payload, 1 + i * ReplicatedBloodFloorResidueState.WireBytes);
            return payload;
        }

        public static bool TryDecodeFloorResidueBaseline(byte[] payload, List<ReplicatedBloodFloorResidueState> output)
        {
            if (output == null)
                throw new ArgumentNullException(nameof(output));
            output.Clear();
            if (payload == null || payload.Length == 0)
                return true;

            int count = payload[0];
            if (count > ReplicatedBloodFloorResidueState.MaxPerRoom)
                return false;
            int expected = 1 + count * ReplicatedBloodFloorResidueState.WireBytes;
            if (payload.Length != expected)
                return false;

            for (int i = 0; i < count; i++)
            {
                if (!ReplicatedBloodFloorResidueState.TryReadFrom(payload, 1 + i * ReplicatedBloodFloorResidueState.WireBytes, ReplicatedBloodFloorResidueState.WireBytes, out var state))
                {
                    output.Clear();
                    return false;
                }
                output.Add(state);
            }
            return true;
        }
    }
}
