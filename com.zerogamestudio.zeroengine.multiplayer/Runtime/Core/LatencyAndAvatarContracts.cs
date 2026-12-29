using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ZeroEngine.Multiplayer
{
    public enum LatencyQualityBand : byte
    {
        Unknown = 0,
        Local = 1,
        Excellent = 2,
        Good = 3,
        Fair = 4,
        Poor = 5
    }

    public enum LatencyRouteKind : byte
    {
        Unknown = 0,
        Loopback = 1,
        Direct = 2,
        Relay = 3,
        Dedicated = 4
    }

    public enum LatencyConfidence : byte
    {
        None = 0,
        Estimated = 1,
        Measured = 2,
        Stale = 3
    }

    public static class LatencyBandClassifier
    {
        public static LatencyQualityBand Classify(int? rttMs, LatencyRouteKind routeKind = LatencyRouteKind.Unknown)
        {
            if (!rttMs.HasValue || rttMs.Value < 0)
            {
                return LatencyQualityBand.Unknown;
            }

            int ms = rttMs.Value;
            if (routeKind == LatencyRouteKind.Loopback && ms == 0)
            {
                return LatencyQualityBand.Local;
            }

            if (ms < 50)
            {
                return LatencyQualityBand.Excellent;
            }

            if (ms < 100)
            {
                return LatencyQualityBand.Good;
            }

            if (ms < 180)
            {
                return LatencyQualityBand.Fair;
            }

            return LatencyQualityBand.Poor;
        }
    }

    public readonly struct RoomLatencyEstimate : IEquatable<RoomLatencyEstimate>
    {
        public RoomLatencyEstimate(
            RoomId roomId,
            UserIdentityKey observer,
            UserIdentityKey target,
            LatencyRouteKind routeKind,
            int? rttMs,
            LatencyQualityBand qualityBand,
            long sampledAtMonotonicMs,
            LatencyConfidence confidence)
        {
            RoomId = roomId;
            Observer = observer;
            Target = target;
            RouteKind = routeKind;
            RttMs = rttMs.HasValue && rttMs.Value >= 0 ? rttMs : (int?)null;
            QualityBand = RttMs.HasValue ? qualityBand : LatencyQualityBand.Unknown;
            SampledAtMonotonicMs = sampledAtMonotonicMs < 0 ? 0 : sampledAtMonotonicMs;
            Confidence = RttMs.HasValue ? confidence : LatencyConfidence.None;
        }

        public RoomId RoomId { get; }
        public UserIdentityKey Observer { get; }
        public UserIdentityKey Target { get; }
        public LatencyRouteKind RouteKind { get; }
        public int? RttMs { get; }
        public LatencyQualityBand QualityBand { get; }
        public long SampledAtMonotonicMs { get; }
        public LatencyConfidence Confidence { get; }

        public bool HasValidRtt =>
            RttMs.HasValue &&
            RttMs.Value >= 0 &&
            QualityBand != LatencyQualityBand.Unknown &&
            Confidence != LatencyConfidence.None;

        public static RoomLatencyEstimate Unknown(RoomId roomId)
        {
            return new RoomLatencyEstimate(
                roomId,
                default,
                default,
                LatencyRouteKind.Unknown,
                null,
                LatencyQualityBand.Unknown,
                0L,
                LatencyConfidence.None);
        }

        public static RoomLatencyEstimate Create(
            RoomId roomId,
            UserIdentityKey observer,
            UserIdentityKey target,
            LatencyRouteKind routeKind,
            int rttMs,
            long sampledAtMonotonicMs,
            LatencyConfidence confidence = LatencyConfidence.Estimated)
        {
            if (rttMs < 0)
            {
                return Unknown(roomId);
            }

            return new RoomLatencyEstimate(
                roomId,
                observer,
                target,
                routeKind,
                rttMs,
                LatencyBandClassifier.Classify(rttMs, routeKind),
                sampledAtMonotonicMs,
                confidence);
        }

        public bool Equals(RoomLatencyEstimate other)
        {
            return RoomId == other.RoomId &&
                   Observer == other.Observer &&
                   Target == other.Target &&
                   RouteKind == other.RouteKind &&
                   RttMs == other.RttMs &&
                   QualityBand == other.QualityBand &&
                   SampledAtMonotonicMs == other.SampledAtMonotonicMs &&
                   Confidence == other.Confidence;
        }

        public override bool Equals(object obj)
        {
            return obj is RoomLatencyEstimate other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(RoomId, Observer, Target, (int)RouteKind, RttMs, (int)QualityBand, SampledAtMonotonicMs, (int)Confidence);
        }

        public static bool operator ==(RoomLatencyEstimate left, RoomLatencyEstimate right) => left.Equals(right);
        public static bool operator !=(RoomLatencyEstimate left, RoomLatencyEstimate right) => !left.Equals(right);
    }

    public readonly struct SessionPeerLatency : IEquatable<SessionPeerLatency>
    {
        public SessionPeerLatency(
            int seatIndex,
            UserIdentityKey observer,
            UserIdentityKey target,
            LatencyRouteKind routeKind,
            int? rttMs,
            LatencyQualityBand qualityBand,
            long sampledAtMonotonicMs,
            LatencyConfidence confidence)
        {
            SeatIndex = seatIndex;
            Observer = observer;
            Target = target;
            RouteKind = routeKind;
            RttMs = rttMs.HasValue && rttMs.Value >= 0 ? rttMs : (int?)null;
            QualityBand = RttMs.HasValue ? qualityBand : LatencyQualityBand.Unknown;
            SampledAtMonotonicMs = sampledAtMonotonicMs < 0 ? 0 : sampledAtMonotonicMs;
            Confidence = RttMs.HasValue ? confidence : LatencyConfidence.None;
        }

        public int SeatIndex { get; }
        public UserIdentityKey Observer { get; }
        public UserIdentityKey Target { get; }
        public LatencyRouteKind RouteKind { get; }
        public int? RttMs { get; }
        public LatencyQualityBand QualityBand { get; }
        public long SampledAtMonotonicMs { get; }
        public LatencyConfidence Confidence { get; }

        public bool HasValidRtt =>
            RttMs.HasValue &&
            RttMs.Value >= 0 &&
            QualityBand != LatencyQualityBand.Unknown &&
            Confidence != LatencyConfidence.None;

        public static SessionPeerLatency Unknown(int seatIndex)
        {
            return new SessionPeerLatency(
                seatIndex,
                default,
                default,
                LatencyRouteKind.Unknown,
                null,
                LatencyQualityBand.Unknown,
                0L,
                LatencyConfidence.None);
        }

        public bool Equals(SessionPeerLatency other)
        {
            return SeatIndex == other.SeatIndex &&
                   Observer == other.Observer &&
                   Target == other.Target &&
                   RouteKind == other.RouteKind &&
                   RttMs == other.RttMs &&
                   QualityBand == other.QualityBand &&
                   SampledAtMonotonicMs == other.SampledAtMonotonicMs &&
                   Confidence == other.Confidence;
        }

        public override bool Equals(object obj)
        {
            return obj is SessionPeerLatency other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(SeatIndex, Observer, Target, (int)RouteKind, RttMs, (int)QualityBand, SampledAtMonotonicMs, (int)Confidence);
        }

        public static bool operator ==(SessionPeerLatency left, SessionPeerLatency right) => left.Equals(right);
        public static bool operator !=(SessionPeerLatency left, SessionPeerLatency right) => !left.Equals(right);
    }

    public interface IRoomLatencyEstimator
    {
        Task<OperationResult<RoomLatencyEstimate>> EstimateRoomLatencyAsync(
            RoomListing room,
            CancellationToken cancellationToken);

        void InvalidateEstimates();
    }

    public interface ISessionLatencyProvider
    {
        bool TryGetPeerLatency(int seatIndex, out SessionPeerLatency latency);
        void CopyAllLatencies(List<SessionPeerLatency> output);
    }

    public enum AvatarSize : byte
    {
        Small = 0,
        Medium = 1,
        Large = 2
    }

    public readonly struct AvatarCacheKey : IEquatable<AvatarCacheKey>
    {
        private readonly string _version;

        public AvatarCacheKey(UserIdentityKey identity, string version, AvatarSize size)
        {
            Identity = identity;
            _version = version == null ? string.Empty : version.Trim();
            Size = size;
        }

        public UserIdentityKey Identity { get; }
        public string Version => _version ?? string.Empty;
        public AvatarSize Size { get; }

        public bool Equals(AvatarCacheKey other)
        {
            return Identity == other.Identity &&
                   string.Equals(Version, other.Version, StringComparison.Ordinal) &&
                   Size == other.Size;
        }

        public override bool Equals(object obj)
        {
            return obj is AvatarCacheKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Identity, StringComparer.Ordinal.GetHashCode(Version), (int)Size);
        }

        public static bool operator ==(AvatarCacheKey left, AvatarCacheKey right) => left.Equals(right);
        public static bool operator !=(AvatarCacheKey left, AvatarCacheKey right) => !left.Equals(right);
    }

    /// <summary>
    /// Immutable RGBA32 avatar payload with checked byte-length validation, hard dimension bounds,
    /// defensive copy isolation, and explicit row-order metadata (Steam top-down vs Unity bottom-up).
    /// </summary>
    public sealed class AvatarImageData
    {
        public const int MaxDimension = 512;
        public const int MaxByteLength = MaxDimension * MaxDimension * 4;

        private readonly byte[] _rgbaBytes;

        private AvatarImageData(int width, int height, byte[] defensiveCopy, bool topDownRowOrder, string version)
        {
            Width = width;
            Height = height;
            _rgbaBytes = defensiveCopy;
            TopDownRowOrder = topDownRowOrder;
            Version = version ?? string.Empty;
        }

        public int Width { get; }
        public int Height { get; }
        public bool TopDownRowOrder { get; }
        public string Version { get; }
        public int ByteLength => _rgbaBytes.Length;

        public static bool TryComputeRgbaByteCount(int width, int height, out int byteCount)
        {
            byteCount = 0;
            if (width <= 0 || height <= 0)
            {
                return false;
            }

            try
            {
                int pixels = checked(width * height);
                byteCount = checked(pixels * 4);
                return byteCount > 0;
            }
            catch (OverflowException)
            {
                byteCount = 0;
                return false;
            }
        }

        public static bool TryCreate(
            int width,
            int height,
            byte[] rgbaPixels,
            bool topDownRowOrder,
            out AvatarImageData data,
            out string error,
            string version = "")
        {
            data = null;
            if (!TryComputeRgbaByteCount(width, height, out int expectedBytes))
            {
                error = "Avatar dimensions are invalid or overflow RGBA32 byte length.";
                return false;
            }

            if (width > MaxDimension || height > MaxDimension || expectedBytes > MaxByteLength)
            {
                error = $"Avatar dimensions exceed maximum {MaxDimension}x{MaxDimension}.";
                return false;
            }

            if (rgbaPixels == null || rgbaPixels.Length != expectedBytes)
            {
                error = "Avatar RGBA32 pixel buffer length does not match width * height * 4.";
                return false;
            }

            byte[] copy = new byte[expectedBytes];
            Buffer.BlockCopy(rgbaPixels, 0, copy, 0, expectedBytes);
            data = new AvatarImageData(width, height, copy, topDownRowOrder, version);
            error = string.Empty;
            return true;
        }

        public ReadOnlySpan<byte> AsRgbaSpan()
        {
            return new ReadOnlySpan<byte>(_rgbaBytes);
        }

        /// <summary>
        /// Returns a fresh RGBA32 byte array. When <paramref name="normalizeBottomUp"/> is true and
        /// <see cref="TopDownRowOrder"/> is true, rows are flipped in a single pass for Unity Texture2D.
        /// </summary>
        public byte[] CopyRgbaBytes(bool normalizeBottomUp = false)
        {
            byte[] output = new byte[_rgbaBytes.Length];
            if (!normalizeBottomUp || !TopDownRowOrder || Height <= 1)
            {
                Buffer.BlockCopy(_rgbaBytes, 0, output, 0, _rgbaBytes.Length);
                return output;
            }

            int rowBytes = Width * 4;
            for (int y = 0; y < Height; y++)
            {
                int srcOffset = y * rowBytes;
                int dstOffset = (Height - 1 - y) * rowBytes;
                Buffer.BlockCopy(_rgbaBytes, srcOffset, output, dstOffset, rowBytes);
            }

            return output;
        }
    }

    public interface IPlayerAvatarProvider
    {
        string ProviderId { get; }

        Task<OperationResult<AvatarImageData>> GetAvatarAsync(
            PlatformUserId userId,
            AvatarSize size,
            CancellationToken cancellationToken);
    }
}
