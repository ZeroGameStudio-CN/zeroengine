using System;
using System.Globalization;
using System.Security.Cryptography;

namespace ZeroEngine.Multiplayer
{
    public readonly struct RoomPasswordAccess
    {
        public const int MaximumPasswordLength = 32;
        public const int CurrentIterations = 100_000;

        private const int SaltByteCount = 16;
        private const int VerifierByteCount = 32;

        private RoomPasswordAccess(string salt, string verifier)
        {
            IsLocked = true;
            Salt = salt;
            Verifier = verifier;
        }

        public bool IsLocked { get; }
        public string Salt { get; }
        public string Verifier { get; }
        public int Iterations => IsLocked ? CurrentIterations : 0;

        public static bool TryCreate(string password, out RoomPasswordAccess access, out string error)
        {
            access = default;
            string normalized = NormalizePassword(password);
            if (normalized.Length > MaximumPasswordLength)
            {
                error = $"Room password must not exceed {MaximumPasswordLength} characters.";
                return false;
            }

            error = string.Empty;
            if (normalized.Length == 0)
            {
                return true;
            }

            var salt = new byte[SaltByteCount];
            using (RandomNumberGenerator generator = RandomNumberGenerator.Create())
            {
                generator.GetBytes(salt);
            }

            access = new RoomPasswordAccess(
                Convert.ToBase64String(salt),
                Convert.ToBase64String(ComputeVerifier(salt, normalized)));
            return true;
        }

        public bool Matches(string password)
        {
            if (!IsLocked)
            {
                return true;
            }

            string normalized = NormalizePassword(password);
            return normalized.Length <= MaximumPasswordLength &&
                TryDecode(Salt, SaltByteCount, out byte[] salt) &&
                TryDecode(Verifier, VerifierByteCount, out byte[] verifier) &&
                CryptographicOperations.FixedTimeEquals(ComputeVerifier(salt, normalized), verifier);
        }

        public static bool TryRead(
            string lockedValue,
            string salt,
            string verifier,
            string iterationsValue,
            out RoomPasswordAccess access)
        {
            access = default;
            if (string.IsNullOrEmpty(lockedValue) || lockedValue == "0")
            {
                return true;
            }

            if (lockedValue != "1" ||
                !int.TryParse(iterationsValue, NumberStyles.None, CultureInfo.InvariantCulture, out int iterations) ||
                iterations != CurrentIterations ||
                !TryDecode(salt, SaltByteCount, out _) ||
                !TryDecode(verifier, VerifierByteCount, out _))
            {
                return false;
            }

            access = new RoomPasswordAccess(salt, verifier);
            return true;
        }

        public static string NormalizePassword(string password)
        {
            return password?.Trim() ?? string.Empty;
        }

        private static byte[] ComputeVerifier(byte[] salt, string password)
        {
            using var derive = new Rfc2898DeriveBytes(
                password,
                salt,
                CurrentIterations,
                HashAlgorithmName.SHA256);
            return derive.GetBytes(VerifierByteCount);
        }

        private static bool TryDecode(string value, int byteCount, out byte[] bytes)
        {
            bytes = new byte[byteCount];
            return Convert.TryFromBase64String(value ?? string.Empty, bytes, out int written) &&
                written == byteCount;
        }
    }
}
