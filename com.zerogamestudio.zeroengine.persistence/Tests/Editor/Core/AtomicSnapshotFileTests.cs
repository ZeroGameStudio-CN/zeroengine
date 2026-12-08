using System;
using System.IO;
using NUnit.Framework;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class AtomicSnapshotFileTests
    {
        [Test]
        public void ObservationsUseAnExistingDirectoryAndJournalsStillCreateTheirSlotRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "ZeAtomicSnapshot-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "state");
            byte[] first = { 1, 2, 3 }, next = { 4, 5 };
            try
            {
                Assert.Throws<DirectoryNotFoundException>(() => AtomicSnapshotFile.Publish(path, first));
                Assert.That(Directory.Exists(root), Is.False);
                AtomicSlotJournalFile.Publish(path, first);
                CollectionAssert.AreEqual(first, File.ReadAllBytes(path));
                using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    AtomicSnapshotFile.Publish(path, next);
                    Assert.That(reader.ReadByte(), Is.EqualTo(1));
                    CollectionAssert.AreEqual(next, File.ReadAllBytes(path));
                }
                CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(root));
            }
            finally { File.Delete(path); if (Directory.Exists(root)) Directory.Delete(root); }
        }
    }
}
