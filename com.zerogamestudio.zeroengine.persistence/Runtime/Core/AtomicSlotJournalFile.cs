using System;
using System.IO;

namespace ZeroEngine.Persistence.Core
{
    /// <summary>Publishes the caller's existing slot journal format into its canonical file.</summary>
    public static class AtomicSlotJournalFile
    {
        public static void Publish(string path, ReadOnlySpan<byte> journalBytes)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("A journal path is required.", nameof(path));

            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(directory));

            AtomicSnapshotFile.ReplaceWithAtomicOps(
                path,
                journalBytes,
                durable: true,
                ignoreMetadataErrors: true,
                persistDirectory: true);
        }

        /// <summary>Uses the caller's atomic move and replacement operations on the fully flushed staging file.</summary>
        public static void Publish(
            string path, ReadOnlySpan<byte> journalBytes,
            Action<string, string> moveFile, Action<string, string, string, bool> replaceFile)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("A journal path is required.", nameof(path));
            if (moveFile == null) throw new ArgumentNullException(nameof(moveFile));
            if (replaceFile == null) throw new ArgumentNullException(nameof(replaceFile));

            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(VerifiedFileIO.ToFileAccessPath(directory));

            AtomicSnapshotFile.Replace(path, journalBytes, durable: true, ignoreMetadataErrors: true,
                moveFile: moveFile, replaceFile: replaceFile);
        }
    }
}
