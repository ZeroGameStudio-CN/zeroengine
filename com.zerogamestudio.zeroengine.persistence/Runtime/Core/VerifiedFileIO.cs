using System;
using System.IO;
using System.Security.Cryptography;

namespace ZeroEngine.Persistence.Core
{
    internal static class VerifiedFileIO
    {
        private const string HexDigits = "0123456789abcdef";

        internal static string ComputeSha256(Stream stream)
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
            using var stream = new FileStream(path, mode, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
    }
}
