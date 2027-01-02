using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Multiplayer.Protocol
{
    /// <summary>
    /// Serializable PCG32 internal state snapshot for <see cref="DeterministicRngStream"/>,
    /// allowing exact mid-room resume across reconnects or checkpoints.
    /// </summary>
    public readonly struct DeterministicRngState : IEquatable<DeterministicRngState>
    {
        public DeterministicRngState(ulong state, ulong increment)
        {
            State = state;
            Increment = increment;
        }

        public ulong State { get; }
        public ulong Increment { get; }
        public bool IsValid => (Increment & 1UL) != 0UL;

        public bool Equals(DeterministicRngState other) =>
            State == other.State && Increment == other.Increment;

        public override bool Equals(object obj) => obj is DeterministicRngState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (State.GetHashCode() * 397) ^ Increment.GetHashCode();
            }
        }

        public static bool operator ==(DeterministicRngState left, DeterministicRngState right) => left.Equals(right);
        public static bool operator !=(DeterministicRngState left, DeterministicRngState right) => !left.Equals(right);
    }

    /// <summary>
    /// Order-independent deterministic seed coordinate scoped to a session seed, room epoch,
    /// domain name, and local key. Child scopes derive independent streams via SHA-256 so
    /// draw counts in one subsystem never perturb another subsystem.
    /// </summary>
    public readonly struct DeterministicSeedScope : IEquatable<DeterministicSeedScope>
    {
        public const int AlgorithmVersion = 1;

        public DeterministicSeedScope(
            ulong sessionSeed,
            uint roomEpoch,
            string domain,
            string localKey = "")
        {
            if (string.IsNullOrWhiteSpace(domain))
                throw new ArgumentException("RNG domain is required.", nameof(domain));

            SessionSeed = sessionSeed;
            RoomEpoch = roomEpoch;
            Domain = domain.Trim();
            LocalKey = string.IsNullOrWhiteSpace(localKey) ? string.Empty : localKey.Trim();
        }

        public ulong SessionSeed { get; }
        public uint RoomEpoch { get; }
        public string Domain { get; }
        public string LocalKey { get; }

        public DeterministicSeedScope DeriveChild(string childKey)
        {
            if (string.IsNullOrWhiteSpace(childKey))
                throw new ArgumentException("Child key is required.", nameof(childKey));

            string trimmed = childKey.Trim();
            string nextKey = string.IsNullOrEmpty(LocalKey) ? trimmed : LocalKey + "/" + trimmed;
            return new DeterministicSeedScope(SessionSeed, RoomEpoch, Domain, nextKey);
        }

        public DeterministicSeedScope DeriveIndex(int index)
        {
            return DeriveChild(index.ToString(CultureInfo.InvariantCulture));
        }

        public DeterministicRngStream CreateStream() => DeterministicRngStream.Create(this);

        public bool Equals(DeterministicSeedScope other) =>
            SessionSeed == other.SessionSeed &&
            RoomEpoch == other.RoomEpoch &&
            string.Equals(Domain, other.Domain, StringComparison.Ordinal) &&
            string.Equals(LocalKey, other.LocalKey, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is DeterministicSeedScope other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = SessionSeed.GetHashCode();
                hash = (hash * 397) ^ (int)RoomEpoch;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Domain ?? string.Empty);
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(LocalKey ?? string.Empty);
                return hash;
            }
        }

        public override string ToString() =>
            string.IsNullOrEmpty(LocalKey)
                ? $"{SessionSeed:x16}:{RoomEpoch}:{Domain}"
                : $"{SessionSeed:x16}:{RoomEpoch}:{Domain}/{LocalKey}";

        public static bool operator ==(DeterministicSeedScope left, DeterministicSeedScope right) => left.Equals(right);
        public static bool operator !=(DeterministicSeedScope left, DeterministicSeedScope right) => !left.Equals(right);
    }

    /// <summary>
    /// Platform-independent SHA-256 + PCG32 deterministic PRNG stream for room generation,
    /// block variant selection, loot rolls, and authoritative minigame outcomes.
    /// </summary>
    public sealed class DeterministicRngStream
    {
        private const ulong PcgMultiplier = 6364136223846793005UL;
        private ulong _state;
        private readonly ulong _increment;

        private DeterministicRngStream(ulong seed, ulong sequence)
        {
            _state = 0UL;
            _increment = unchecked((sequence << 1) | 1UL);
            NextUInt();
            _state = unchecked(_state + seed);
            NextUInt();
        }

        private DeterministicRngStream(DeterministicRngState snapshot)
        {
            if (!snapshot.IsValid)
                throw new ArgumentException("RNG snapshot increment must be odd.", nameof(snapshot));
            _state = snapshot.State;
            _increment = snapshot.Increment;
        }

        public static DeterministicRngStream Create(
            ulong sessionSeed,
            uint roomEpoch,
            string domain,
            string localKey = "")
        {
            return Create(new DeterministicSeedScope(sessionSeed, roomEpoch, domain, localKey));
        }

        public static DeterministicRngStream Create(DeterministicSeedScope scope)
        {
            if (string.IsNullOrWhiteSpace(scope.Domain))
                throw new ArgumentException("RNG scope domain is required.", nameof(scope));

            byte[] payload;
            using (var ms = new MemoryStream(64))
            using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write("ZE.MP.RNG");
                writer.Write(DeterministicSeedScope.AlgorithmVersion);
                writer.Write(scope.SessionSeed);
                writer.Write(scope.RoomEpoch);
                writer.Write(scope.Domain);
                writer.Write(scope.LocalKey ?? string.Empty);
                writer.Flush();
                payload = ms.ToArray();
            }

            byte[] digest;
            using (SHA256 sha = SHA256.Create())
            {
                digest = sha.ComputeHash(payload);
            }

            ulong seed = ReadUInt64LittleEndian(digest, 0);
            ulong sequence = ReadUInt64LittleEndian(digest, 8);
            return new DeterministicRngStream(seed, sequence);
        }

        public static DeterministicRngStream Restore(DeterministicRngState snapshot) =>
            new DeterministicRngStream(snapshot);

        public DeterministicRngState CaptureState() => new DeterministicRngState(_state, _increment);

        public uint NextUInt()
        {
            ulong previous = _state;
            _state = unchecked(previous * PcgMultiplier + _increment);
            uint shifted = (uint)(((previous >> 18) ^ previous) >> 27);
            int rotate = (int)(previous >> 59);
            return (shifted >> rotate) | (shifted << ((-rotate) & 31));
        }

        public ulong NextULong()
        {
            return ((ulong)NextUInt() << 32) | NextUInt();
        }

        public ulong NextBelow(ulong upperExclusive)
        {
            if (upperExclusive == 0UL)
                throw new ArgumentOutOfRangeException(nameof(upperExclusive), "Upper bound must be positive.");

            ulong threshold = unchecked(0UL - upperExclusive) % upperExclusive;
            ulong value;
            do
            {
                value = NextULong();
            }
            while (value < threshold);

            return value % upperExclusive;
        }

        public int NextInt(int maxExclusive)
        {
            if (maxExclusive <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxExclusive), "Upper bound must be positive.");
            return (int)NextBelow((ulong)maxExclusive);
        }

        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
                throw new ArgumentOutOfRangeException(nameof(maxExclusive), "Upper bound must exceed lower bound.");

            ulong span = (ulong)((long)maxExclusive - minInclusive);
            return (int)(minInclusive + (long)NextBelow(span));
        }

        /// <summary>Returns a uniform double in [0.0, 1.0) using 53 bits of precision.</summary>
        public double NextDouble()
        {
            ulong bits = NextULong() >> 11;
            return bits * (1.0 / 9007199254740992.0);
        }

        /// <summary>Returns a uniform float in [0.0f, 1.0f) using 24 bits of precision.</summary>
        public float NextFloat()
        {
            uint bits = NextUInt() >> 8;
            return bits * (1.0f / 16777216.0f);
        }

        public bool NextBool(double probability = 0.5)
        {
            if (double.IsNaN(probability) || probability <= 0.0)
                return false;
            if (probability >= 1.0)
                return true;
            return NextDouble() < probability;
        }

        public int NextWeightedIndex(IReadOnlyList<int> weights)
        {
            if (weights == null || weights.Count == 0)
                throw new ArgumentException("Weights cannot be empty.", nameof(weights));

            ulong total = 0UL;
            for (int i = 0; i < weights.Count; i++)
            {
                int w = weights[i];
                if (w < 0)
                    throw new ArgumentOutOfRangeException(nameof(weights), "Weights cannot be negative.");
                total = checked(total + (ulong)w);
            }

            if (total == 0UL)
                throw new ArgumentException("Total weight must be positive.", nameof(weights));

            ulong ticket = NextBelow(total);
            for (int i = 0; i < weights.Count; i++)
            {
                ulong w = (ulong)weights[i];
                if (w == 0UL)
                    continue;
                if (ticket < w)
                    return i;
                ticket -= w;
            }

            return weights.Count - 1;
        }

        public void Shuffle<T>(IList<T> items)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));

            for (int i = items.Count - 1; i > 0; i--)
            {
                int j = NextInt(i + 1);
                if (j != i)
                {
                    T temp = items[i];
                    items[i] = items[j];
                    items[j] = temp;
                }
            }
        }

        private static ulong ReadUInt64LittleEndian(byte[] bytes, int offset)
        {
            ulong value = 0UL;
            for (int i = 0; i < 8; i++)
                value |= (ulong)bytes[offset + i] << (i * 8);
            return value;
        }
    }
}
