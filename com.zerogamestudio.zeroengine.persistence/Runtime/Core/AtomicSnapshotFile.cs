using System;
using System.IO;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>Atomically publishes a whole snapshot in an existing directory for concurrent readers.</summary>
    public static class AtomicSnapshotFile
    {
        public static void Publish(string path, ReadOnlySpan<byte> bytes)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("A snapshot path is required.", nameof(path));
            Replace(path, bytes, durable: false, ignoreMetadataErrors: false,
                moveFile: File.Move, replaceFile: File.Replace);
        }

        internal static void Replace(
            string path, ReadOnlySpan<byte> bytes, bool durable, bool ignoreMetadataErrors,
            Action<string, string> moveFile, Action<string, string, string, bool> replaceFile)
        {
            string temporary = path + ".tmp." + Guid.NewGuid().ToString("N");
            string accessTarget = VerifiedFileIO.ToFileAccessPath(path);
            string accessTemporary = VerifiedFileIO.ToFileAccessPath(temporary);
            try
            {
                if (durable) VerifiedFileIO.WriteDurable(accessTemporary, bytes, FileMode.CreateNew);
                else
                {
                    using var stream = new FileStream(accessTemporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    stream.Write(bytes);
                }
                if (File.Exists(accessTarget)) replaceFile(accessTemporary, accessTarget, null, ignoreMetadataErrors);
                else moveFile(accessTemporary, accessTarget);
            }
            finally
            {
                if (File.Exists(accessTemporary)) File.Delete(accessTemporary);
            }
        }
    }
}
