using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.Persistence.Core.Tests
{
    public sealed class AtomicVerifiedFileStoreTests
    {
        private string _directory;
        private AtomicVerifiedFileStore<string> _store;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "ZE-VerifiedFile-" + Guid.NewGuid().ToString("N"));
            _store = CreateStore(Encode);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }

        [Test]
        public void ValidPrimaryRotatesToPreviousAndReportsTheHashOfStoredBytes()
        {
            Assert.That(_store.Read().Status, Is.EqualTo(VerifiedFileStatus.Missing));
            Assert.That(_store.Write("first").Succeeded, Is.True);
            Assert.That(_store.Write("second").Succeeded, Is.True);

            VerifiedFileResult<string> result = _store.Read();
            Assert.That(result.Payload, Is.EqualTo("second"));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(Encode("first")));
            using var sha = SHA256.Create();
            string expected = BitConverter.ToString(sha.ComputeHash(Encode("second"))).Replace("-", "").ToLowerInvariant();
            Assert.That(result.Sha256, Is.EqualTo(expected));
            Assert.That(File.Exists(_store.PendingPath), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RepairPreservesThePreviousGenerationWhenPrimaryIsCorruptOrAbsent(bool missing)
        {
            SeedTwoGenerations();
            if (missing)
                File.Delete(_store.CurrentPath);
            else
                File.WriteAllText(_store.CurrentPath, "torn write");
            File.WriteAllBytes(_store.PendingPath, Encode("interrupted candidate"));

            var recovered = _store.Read();
            Assert.That(recovered.Status, Is.EqualTo(VerifiedFileStatus.RecoveredBackup));
            Assert.That(recovered.Payload, Is.EqualTo("first"));
            Assert.That(recovered.Diagnostic, Is.EqualTo(missing ? null : "invalid envelope"));
            Assert.That(_store.Write("repaired").Succeeded, Is.True);
            Assert.That(_store.Read().Payload, Is.EqualTo("repaired"));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(Encode("first")));
            Assert.That(File.Exists(_store.PendingPath), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UnsupportedSchemaPreservesBothGenerations(bool unknownInPrevious)
        {
            SeedTwoGenerations();
            if (unknownInPrevious)
            {
                File.WriteAllText(_store.CurrentPath, "torn write");
                File.WriteAllText(_store.PreviousPath, "v2:future schema");
            }
            else
            {
                File.WriteAllText(_store.CurrentPath, "v2:future schema");
            }
            byte[] oldCurrent = File.ReadAllBytes(_store.CurrentPath);
            byte[] oldPrevious = File.ReadAllBytes(_store.PreviousPath);

            Assert.That(_store.Read().Status, Is.EqualTo(VerifiedFileStatus.UnsupportedSchema));
            Assert.That(_store.Write("older version").Status, Is.EqualTo(VerifiedFileStatus.UnsupportedSchema));
            Assert.That(File.ReadAllBytes(_store.CurrentPath), Is.EqualTo(oldCurrent));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(oldPrevious));
        }

        [Test]
        public void InvalidPendingBytesNeverReplaceEitherGeneration()
        {
            SeedTwoGenerations();
            var badWriter = CreateStore(_ => Encoding.UTF8.GetBytes("invalid envelope"));
            Assert.That(badWriter.Write("candidate").Status, Is.EqualTo(VerifiedFileStatus.Corrupt));
            Assert.That(_store.Read().Payload, Is.EqualTo("second"));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(Encode("first")));
            Assert.That(File.Exists(_store.PendingPath), Is.False);
        }

        [Test]
        public void RevisionPolicyCanRejectUsingTheRecoveredGeneration()
        {
            SeedTwoGenerations();
            File.WriteAllText(_store.CurrentPath, "torn write");

            VerifiedFileResult<string> result = _store.Write("stale", (baseline, pending) =>
            {
                Assert.That(baseline.Status, Is.EqualTo(VerifiedFileStatus.RecoveredBackup));
                Assert.That(baseline.Payload, Is.EqualTo("first"));
                Assert.That(pending.Payload, Is.EqualTo("stale"));
                return VerifiedFileWriteDecision.Reject;
            });

            Assert.That(result.Status, Is.EqualTo(VerifiedFileStatus.Rejected));
            Assert.That(File.ReadAllText(_store.CurrentPath), Is.EqualTo("torn write"));
            Assert.That(_store.Read().Payload, Is.EqualTo("first"));
        }

        [Test]
        public void KeepingAnIdenticalCommittedWritePreservesPrevious()
        {
            SeedTwoGenerations();
            VerifiedFileWriteDecision SelectWrite(VerifiedFileResult<string> current, VerifiedFileResult<string> pending) =>
                current.Payload == pending.Payload ? VerifiedFileWriteDecision.KeepCurrent : VerifiedFileWriteDecision.Reject;

            Assert.That(_store.Write("second", SelectWrite).Succeeded, Is.True);
            Assert.That(_store.Write("third", SelectWrite).Status, Is.EqualTo(VerifiedFileStatus.Rejected));
            Assert.That(_store.Read().Payload, Is.EqualTo("second"));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(Encode("first")));
        }

        [Test]
        public void InterruptionBeforePromotionLeavesTheLastGoodBackupReadable()
        {
            SeedTwoGenerations();
            File.WriteAllText(_store.CurrentPath, "torn write");

            VerifiedFileResult<string> failed = _store.Write("repair",
                (_, _) => throw new IOException("interrupted before publication"));

            Assert.That(failed.Status, Is.EqualTo(VerifiedFileStatus.IoFailure));
            Assert.That(File.ReadAllText(_store.CurrentPath), Is.EqualTo("torn write"));
            Assert.That(_store.Read().Payload, Is.EqualTo("first"));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(Encode("first")));
        }

        [Test]
        public void OverlappingWriterCannotPublishOrRemoveTheInFlightPendingFile()
        {
            SeedTwoGenerations();
            var competingStore = CreateStore(Encode);

            VerifiedFileResult<string> committed = _store.Write("owner", (_, pending) =>
            {
                VerifyCompetingWrite(competingStore);
                Assert.That(File.ReadAllBytes(pending.Path), Is.EqualTo(Encode("owner")));
                Assert.That(competingStore.Read().Payload, Is.EqualTo("second"));
                return VerifiedFileWriteDecision.Publish;
            });

            Assert.That(committed.Payload, Is.EqualTo("owner"));
            Assert.That(_store.Read().Payload, Is.EqualTo("owner"));
            Assert.That(File.ReadAllBytes(_store.PreviousPath), Is.EqualTo(Encode("second")));
        }

        private static void VerifyCompetingWrite(AtomicVerifiedFileStore<string> competingStore)
        {
            var busy = Task.Run(() => competingStore.Write("competitor")).GetAwaiter().GetResult();
            Assert.That(busy.Status, Is.EqualTo(VerifiedFileStatus.IoFailure));
        }

        private AtomicVerifiedFileStore<string> CreateStore(Func<string, byte[]> encode) =>
            new AtomicVerifiedFileStore<string>(Path.Combine(_directory, "slot"), encode, Decode);

        private void SeedTwoGenerations()
        {
            Assert.That(_store.Write("first").Succeeded, Is.True);
            Assert.That(_store.Write("second").Succeeded, Is.True);
        }

        private static byte[] Encode(string payload) => Encoding.UTF8.GetBytes("v1:" + payload);

        private static VerifiedFileStatus Decode(Stream input, out string value, out string diagnostic)
        {
            using var reader = new StreamReader(input, Encoding.UTF8, false, 1024, leaveOpen: true);
            string text = reader.ReadToEnd();
            value = null;
            diagnostic = null;
            if (text.StartsWith("v1:", StringComparison.Ordinal))
            {
                value = text.Substring(3);
                return VerifiedFileStatus.Valid;
            }
            if (text.StartsWith("v2:", StringComparison.Ordinal))
            {
                diagnostic = "unsupported schema";
                return VerifiedFileStatus.UnsupportedSchema;
            }
            diagnostic = "invalid envelope";
            return VerifiedFileStatus.Corrupt;
        }
    }
}
