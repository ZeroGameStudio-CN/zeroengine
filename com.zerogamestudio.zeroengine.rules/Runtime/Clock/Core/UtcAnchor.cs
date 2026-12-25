using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Clock
{
    /// <summary>Persist the entire record together. A missing record is a first run.</summary>
    public interface IUtcAnchorStore
    {
        bool TryLoad(out UtcAnchor record);
        void Save(UtcAnchor record);
    }

    /// <summary>Compatibility checksum for local corruption detection. Never establishes online trust.</summary>
    public readonly struct UtcAnchor
    {
        public long HighWaterUtcTicks { get; }
        public long LastVerifiedUtcTicks { get; }
        public string Signature { get; }

        public bool HasHighWater => HighWaterUtcTicks > 0;
        public bool HasVerified => LastVerifiedUtcTicks > 0;

        public DateTime HighWaterUtc => HasHighWater
            ? new DateTime(HighWaterUtcTicks, DateTimeKind.Utc)
            : DateTime.MinValue;

        public DateTime LastVerifiedUtc => HasVerified
            ? new DateTime(LastVerifiedUtcTicks, DateTimeKind.Utc)
            : DateTime.MinValue;

        public UtcAnchor(long highWaterUtcTicks, long lastVerifiedUtcTicks, string signature)
        {
            HighWaterUtcTicks = highWaterUtcTicks;
            LastVerifiedUtcTicks = lastVerifiedUtcTicks;
            Signature = signature ?? string.Empty;
        }

        public static UtcAnchor CreateSigned(DateTime highWaterUtc, DateTime lastVerifiedUtc, string salt)
        {
            long hw = highWaterUtc > DateTime.MinValue ? DateTime.SpecifyKind(highWaterUtc, DateTimeKind.Utc).Ticks : 0L;
            long lv = lastVerifiedUtc > DateTime.MinValue ? DateTime.SpecifyKind(lastVerifiedUtc, DateTimeKind.Utc).Ticks : 0L;
            string sig = ComputeSignature(hw, lv, salt);
            return new UtcAnchor(hw, lv, sig);
        }

        public bool VerifySignature(string salt)
        {
            if (string.IsNullOrEmpty(Signature))
                return false;

            string expected = ComputeSignature(HighWaterUtcTicks, LastVerifiedUtcTicks, salt);
            return string.Equals(Signature, expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string ComputeSignature(long highWaterTicks, long lastVerifiedTicks, string salt)
        {
            string payload = $"{highWaterTicks}|{lastVerifiedTicks}|{salt ?? string.Empty}";
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
