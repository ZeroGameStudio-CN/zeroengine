using System;
using System.Text;

#nullable enable

namespace ZeroEngine.DailyChallenge
{
    /// <summary>
    /// Cross-platform deterministic UTC daily seed generator built on UTF-8 FNV-1a (64-bit)
    /// and SplitMix64 mixing. Never relies on platform/process-randomized <see cref="string.GetHashCode()"/>.
    /// </summary>
    public static class DailyChallengeSeedGenerator
    {
        private const ulong FnvOffsetBasis64 = 14695981039346656037ul;
        private const ulong FnvPrime64 = 1099511628211ul;

        public static ulong ComputeSeed(DailyChallengeDateKey date, string? rulesetId = "default", string? salt = "")
        {
            if (!date.IsValid)
                throw new ArgumentException("Valid UTC daily challenge date is required.", nameof(date));

            string normalizedRuleset = string.IsNullOrWhiteSpace(rulesetId) ? "default" : rulesetId!.Trim();
            string normalizedSalt = salt != null ? salt.Trim() : string.Empty;

            ulong hash = FnvOffsetBasis64;
            hash = HashUtf8(hash, "zeroengine.daily.v1");
            hash = HashByte(hash, (byte)'|');
            hash = HashUtf8(hash, date.IsoDate);
            hash = HashByte(hash, (byte)'|');
            hash = HashUtf8(hash, normalizedRuleset);
            if (normalizedSalt.Length > 0)
            {
                hash = HashByte(hash, (byte)'|');
                hash = HashUtf8(hash, normalizedSalt);
            }

            return SplitMix64(hash);
        }

        public static int ComputeSeed32(DailyChallengeDateKey date, string? rulesetId = "default", string? salt = "")
        {
            ulong seed64 = ComputeSeed(date, rulesetId, salt);
            return (int)(seed64 & 0x7FFFFFFFul);
        }

        public static ulong ComputeSubSeed(ulong dailySeed, string streamName)
        {
            if (string.IsNullOrWhiteSpace(streamName))
                throw new ArgumentException("Stream name is required.", nameof(streamName));

            ulong hash = FnvOffsetBasis64;
            for (int i = 0; i < 8; i++)
                hash = HashByte(hash, (byte)((dailySeed >> (i * 8)) & 0xFFul));
            hash = HashByte(hash, (byte)'|');
            hash = HashUtf8(hash, streamName.Trim());
            return SplitMix64(hash);
        }

        private static ulong HashUtf8(ulong hash, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            for (int i = 0; i < bytes.Length; i++)
                hash = HashByte(hash, bytes[i]);
            return hash;
        }

        private static ulong HashByte(ulong hash, byte value)
        {
            hash ^= value;
            hash *= FnvPrime64;
            return hash;
        }

        private static ulong SplitMix64(ulong state)
        {
            ulong z = state + 0x9E3779B97F4A7C15ul;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return z ^ (z >> 31);
        }
    }
}
