using System;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class AtomicSlotJournalFileTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void CallerFileOperationsReceiveTheStagedJournalAndKeepOtherFiles(bool failReplacement)
        {
            string root = Path.Combine(Path.GetTempPath(), "ZeJournalPromotion-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "slot.es3.txn.json");
            string other = path + ".tmp.another-writer";
            byte[] prepared = Encoding.UTF8.GetBytes("prepared");
            byte[] publishing = Encoding.UTF8.GetBytes("publishing");
            int moves = 0;
            int replacements = 0;
            string lastReplaceSource = null;

            void Move(string source, string destination)
            {
                moves++;
                Assert.That(destination, Is.EqualTo(path));
                Assert.That(Path.GetDirectoryName(source), Is.EqualTo(root));
                CollectionAssert.AreEqual(prepared, File.ReadAllBytes(source));
                File.Move(source, destination);
            }

            void Replace(string source, string destination, string backup, bool ignoreMetadataErrors)
            {
                replacements++;
                lastReplaceSource = source;
                Assert.That(destination, Is.EqualTo(path));
                Assert.That(backup, Is.Null);
                Assert.That(ignoreMetadataErrors, Is.True);
                CollectionAssert.AreEqual(publishing, File.ReadAllBytes(source));
                if (failReplacement) throw new IOException("Promotion was refused.");
                File.Replace(source, destination, backup, ignoreMetadataErrors);
            }

            try
            {
                AtomicSlotJournalFile.Publish(path, prepared, Move, Replace);
                File.WriteAllText(other, "other writer");
                if (failReplacement)
                    Assert.Throws<IOException>(() => AtomicSlotJournalFile.Publish(path, publishing, Move, Replace));
                else
                    AtomicSlotJournalFile.Publish(path, publishing, Move, Replace);

                Assert.That(moves, Is.EqualTo(1));
                Assert.That(replacements, Is.EqualTo(1));
                CollectionAssert.AreEqual(failReplacement ? prepared : publishing, File.ReadAllBytes(path));
                Assert.That(File.ReadAllText(other), Is.EqualTo("other writer"));
                if (!failReplacement || HandleBoundFileOps.IsWindowsPlatform)
                {
                    CollectionAssert.AreEquivalent(new[] {path, other}, Directory.GetFiles(root));
                }
                else
                {
                    // On POSIX, delegated failure before move preserves our exact unmoved temp intact
                    // without path-based unlink and without misclassifying it as an exchange conflict.
                    Assert.That(lastReplaceSource, Is.Not.Null);
                    Assert.That(File.Exists(lastReplaceSource), Is.True);
                    CollectionAssert.AreEqual(publishing, File.ReadAllBytes(lastReplaceSource));
                    Assert.That(Directory.GetFiles(root, "*" + AtomicFileOps.ExchangeConflictInfix + "*"), Is.Empty);
                    CollectionAssert.AreEquivalent(new[] { path, other, lastReplaceSource }, Directory.GetFiles(root));
                }
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public void PublishesRawJournalAndAtomicallyReplacesItWithNextState()
        {
            string root = Path.Combine(Path.GetTempPath(), "ZeAtomicSlotJournal-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "slot.es3.txn.json");
            byte[] prepared = Encoding.UTF8.GetBytes("{\"JournalSchemaVersion\":1,\"State\":1}");
            byte[] publishing = Encoding.UTF8.GetBytes("{\"JournalSchemaVersion\":1,\"State\":4}");
            try
            {
                AtomicSlotJournalFile.Publish(path, prepared);
                CollectionAssert.AreEqual(prepared, File.ReadAllBytes(path));

                using var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                AtomicSlotJournalFile.Publish(path, publishing);
                CollectionAssert.AreEqual(publishing, File.ReadAllBytes(path));
                using var oldBytes = new MemoryStream();
                original.CopyTo(oldBytes);
                CollectionAssert.AreEqual(prepared, oldBytes.ToArray());
                CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(root));
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, recursive: true);
            }
        }

        [Test]
        public void VerifiedFileIO_DigestEqualsIsCaseInsensitiveOnlyForValidSha256Hex()
        {
            string lower = new string('a', 64);
            string upper = new string('A', 64);
            Assert.That(VerifiedFileIO.DigestEquals(lower, upper), Is.True);
            Assert.That(VerifiedFileIO.NormalizeSha256(upper), Is.EqualTo(lower));
            Assert.That(VerifiedFileIO.DigestEquals("<missing>", "<missing>"), Is.True);
            Assert.That(VerifiedFileIO.DigestEquals("<missing>", "<MISSING>"), Is.False);
            Assert.That(VerifiedFileIO.DigestEquals(lower, new string('b', 64)), Is.False);
            Assert.That(VerifiedFileIO.IsSha256Hex(new string('g', 64)), Is.False);
        }

        [Test]
        public void AtomicSlotJournalFile_PublishesAndReplacesAcrossLongWindowsPaths()
        {
            string root = Path.Combine(Path.GetTempPath(), "ZeLongJournal-" + Guid.NewGuid().ToString("N"));
            string deepDir = root;
            while (deepDir.Length < 245)
                deepDir = Path.Combine(deepDir, "segment_long_path_0123456789");
            string journalPath = Path.Combine(deepDir, "Slot_1.es3.txn.journal.json");
            byte[] first = Encoding.UTF8.GetBytes("{\"JournalSchemaVersion\":1,\"State\":1}");
            byte[] second = Encoding.UTF8.GetBytes("{\"JournalSchemaVersion\":1,\"State\":4}");

            try
            {
                if (Path.DirectorySeparatorChar == '\\')
                {
                    Assert.That(journalPath.Length, Is.GreaterThanOrEqualTo(260));
                    Assert.That(
                        VerifiedFileIO.ToFileAccessPath(journalPath).StartsWith(@"\\?\", StringComparison.Ordinal),
                        Is.True);
                }

                AtomicSlotJournalFile.Publish(journalPath, first);
                CollectionAssert.AreEqual(first, File.ReadAllBytes(VerifiedFileIO.ToFileAccessPath(journalPath)));

                AtomicSlotJournalFile.Publish(journalPath, second);
                CollectionAssert.AreEqual(second, File.ReadAllBytes(VerifiedFileIO.ToFileAccessPath(journalPath)));
            }
            finally
            {
                string accessRoot = VerifiedFileIO.ToFileAccessPath(root);
                if (Directory.Exists(accessRoot))
                    Directory.Delete(accessRoot, recursive: true);
            }
        }
    }
}
