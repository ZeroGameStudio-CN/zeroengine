using System;
using System.IO;
using System.Security.Cryptography;

namespace ZeroEngine.Persistence.Core
{
    public static class VerifiedFileIO
    {
        private const string HexDigits = "0123456789abcdef";
        private const int WindowsLegacyMaxPath = 260;

        public static StringComparer PathComparer =>
            Path.DirectorySeparatorChar == '\\'
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;

        public static string ToFileAccessPath(string path)
        {
            if (Path.DirectorySeparatorChar != '\\' ||
                string.IsNullOrEmpty(path) ||
                path.Length < WindowsLegacyMaxPath ||
                path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                path.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                return path;
            }

            string fullPath = Path.GetFullPath(path);
            if (fullPath.Length < WindowsLegacyMaxPath)
                return fullPath;
            return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + fullPath.Substring(2)
                : @"\\?\" + fullPath;
        }

        public static bool IsSha256Hex(string value)
        {
            if (value == null || value.Length != 64)
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                char digit = value[i];
                bool isHex = (digit >= '0' && digit <= '9') ||
                             (digit >= 'a' && digit <= 'f') ||
                             (digit >= 'A' && digit <= 'F');
                if (!isHex)
                    return false;
            }

            return true;
        }

        public static string NormalizeSha256(string value) =>
            IsSha256Hex(value) ? value.ToLowerInvariant() : value;

        public static bool DigestEquals(string left, string right)
        {
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
                return false;

            if (IsSha256Hex(left) && IsSha256Hex(right))
                return StringComparer.OrdinalIgnoreCase.Equals(left, right);

            return StringComparer.Ordinal.Equals(left, right);
        }

        public static string ComputeSha256(Stream stream)
        {
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(stream);
            var hex = new char[digest.Length * 2];
            for (int i = 0; i < digest.Length; i++)
            {
                hex[i * 2] = HexDigits[digest[i] >> 4];
                hex[i * 2 + 1] = HexDigits[digest[i] & 0x0f];
            }
            return new string(hex);
        }

        internal static void WriteDurable(string path, ReadOnlySpan<byte> bytes, FileMode mode)
        {
            using var stream = new FileStream(ToFileAccessPath(path), mode, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }
}
