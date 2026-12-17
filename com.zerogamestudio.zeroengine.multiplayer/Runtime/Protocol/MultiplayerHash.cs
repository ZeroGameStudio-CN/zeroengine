using System;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Multiplayer.Protocol
{
    /// <summary>
    /// Canonical UTF-8 FNV-1a and SHA-256 hashing utilities so consumers never maintain divergent hash copies.
    /// </summary>
    public static class MultiplayerHash
    {
        public const ulong Fnv1a64OffsetBasis = 14695981039346656037ul;
        public const ulong Fnv1a64Prime = 1099511628211ul;
        public const uint Fnv1a32OffsetBasis = 2166136261u;
        public const uint Fnv1a32Prime = 16777619u;

        public static ulong ComputeFnv1a64(ReadOnlySpan<byte> bytes)
        {
            ulong hash = Fnv1a64OffsetBasis;
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= Fnv1a64Prime;
            }

            return hash;
        }

        public static ulong ComputeFnv1a64(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0)
                return Fnv1a64OffsetBasis;
            return ComputeFnv1a64(bytes.AsSpan());
        }

        public static ulong ComputeFnv1a64(string text)
        {
            if (string.IsNullOrEmpty(text))
                return Fnv1a64OffsetBasis;

            return ComputeFnv1a64(Encoding.UTF8.GetBytes(text));
        }

        public static uint ComputeFnv1a32(ReadOnlySpan<byte> bytes)
        {
            uint hash = Fnv1a32OffsetBasis;
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= Fnv1a32Prime;
            }

            return hash;
        }

        public static uint ComputeFnv1a32(string text)
        {
            if (string.IsNullOrEmpty(text))
                return Fnv1a32OffsetBasis;

            return ComputeFnv1a32(Encoding.UTF8.GetBytes(text));
        }

        public static string ComputeSha256Hex(byte[] bytes)
        {
            byte[] source = bytes ?? Array.Empty<byte>();
            using var sha256 = SHA256.Create();
            byte[] digest = sha256.ComputeHash(source);
            return ToLowerHex(digest);
        }

        public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty)
                return ComputeSha256Hex(Array.Empty<byte>());

            return ComputeSha256Hex(bytes.ToArray());
        }

        public static string ComputeSha256Hex(string text)
        {
            return ComputeSha256Hex(string.IsNullOrEmpty(text) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(text));
        }

        public static bool TryNormalizeSha256Hex(string candidate, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(candidate))
                return false;

            string trimmed = candidate.Trim();
            if (trimmed.Length != 64)
                return false;

            var chars = new char[64];
            for (int i = 0; i < 64; i++)
            {
                char c = trimmed[i];
                if (c >= '0' && c <= '9')
                    chars[i] = c;
                else if (c >= 'a' && c <= 'f')
                    chars[i] = c;
                else if (c >= 'A' && c <= 'F')
                    chars[i] = (char)(c + ('a' - 'A'));
                else
                    return false;
            }

            normalized = new string(chars);
            return true;
        }

        private static string ToLowerHex(byte[] bytes)
        {
            const string hexDigits = "0123456789abcdef";
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                byte value = bytes[i];
                chars[i * 2] = hexDigits[value >> 4];
                chars[i * 2 + 1] = hexDigits[value & 0x0F];
            }

            return new string(chars);
        }
    }

    /// <summary>Incremental, allocation-free UTF-8 FNV-1a 64-bit hasher for structured contracts.</summary>
    public struct Fnv1a64Builder
    {
        private ulong _hash;
        private bool _initialized;

        public ulong Value => _initialized ? _hash : MultiplayerHash.Fnv1a64OffsetBasis;

        private void EnsureInitialized()
        {
            if (!_initialized)
            {
                _hash = MultiplayerHash.Fnv1a64OffsetBasis;
                _initialized = true;
            }
        }

        public void AddByte(byte value)
        {
            EnsureInitialized();
            _hash ^= value;
            _hash *= MultiplayerHash.Fnv1a64Prime;
        }

        public void AddBool(bool value) => AddByte(value ? (byte)1 : (byte)0);

        public void AddInt32(int value) => AddUInt32(unchecked((uint)value));

        public void AddUInt32(uint value)
        {
            AddByte((byte)(value & 0xFFu));
            AddByte((byte)((value >> 8) & 0xFFu));
            AddByte((byte)((value >> 16) & 0xFFu));
            AddByte((byte)((value >> 24) & 0xFFu));
        }

        public void AddInt64(long value) => AddUInt64(unchecked((ulong)value));

        public void AddUInt64(ulong value)
        {
            AddUInt32((uint)(value & 0xFFFFFFFFul));
            AddUInt32((uint)(value >> 32));
        }

        public void AddBytes(ReadOnlySpan<byte> bytes)
        {
            EnsureInitialized();
            AddInt32(bytes.Length);
            for (int i = 0; i < bytes.Length; i++)
            {
                _hash ^= bytes[i];
                _hash *= MultiplayerHash.Fnv1a64Prime;
            }
        }

        public void AddString(string value)
        {
            if (value == null)
            {
                AddInt32(-1);
                return;
            }

            if (value.Length == 0)
            {
                AddInt32(0);
                return;
            }

            AddBytes(Encoding.UTF8.GetBytes(value));
        }
    }
}
