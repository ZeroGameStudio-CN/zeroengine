using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence.Tests
{
    public sealed class SlotTransactionDirectPublishAndOwnershipTests
    {
        private string _dir;
        private string _livePath;
        private FileSlotTransactionStorage _storage;
        private SlotWriteProtectionGate _guard;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "ZE-SlotDirectPub-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _livePath = Path.Combine(_dir, "Slot_1.dat");
            _storage = new FileSlotTransactionStorage();
            _guard = new SlotWriteProtectionGate();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }

        private sealed class RecordingProfile : SlotTransactionProfile
        {
            private readonly SlotTransactionJournalStore _inner;
            public readonly List<SlotTransactionState> WrittenStates = new List<SlotTransactionState>();
            private readonly bool _supportsDirect;
            public bool ThrowAfterPublishingWrite;

            public RecordingProfile(string livePath, ISlotTransactionStorage storage, bool supportsDirect)
            {
                _inner = new SlotTransactionJournalStore(livePath, storage);
                _supportsDirect = supportsDirect;
            }

            public override bool SupportsDirectPublishFromWritten => _supportsDirect;
            public override string JournalPath => _inner.JournalPath;
            public override SlotTransactionJournal Read() => _inner.Read();
            public override void Write(SlotTransactionJournal journal)
            {
                WrittenStates.Add(journal.State);
                _inner.Write(journal);
                if (ThrowAfterPublishingWrite && journal.State == SlotTransactionState.Publishing)
                    throw new IOException("Simulated directory barrier failure after Publishing publish.");
            }
            public override void CleanupOrphanedTemps(SlotTransactionJournal authoritativeJournal) => _inner.CleanupOrphanedTemps(authoritativeJournal);
            public override bool HasUnexpectedArtifacts(IReadOnlyList<string> artifacts, string candidate, string rollback) => false;
            public override SlotTransactionResult PlanArtifacts(string transactionId, string baseSha256, string rollbackPath, bool boundedRotation, out string expectedRotatedSha256)
            {
                expectedRotatedSha256 = null;
                return null;
            }
            public override bool CleanupArtifacts(SlotTransactionJournal journal, string candidate, string rollback) => true;
            public override void ArchiveCompletedEvidence(IReadOnlyList<string> artifacts, string liveSha256) { }
        }

        [Test]
        public void DirectPublishFromWritten_SkipsCandidateValidatedWriteWhileLegacyProfileKeepsIt()
        {
            var directProfile = new RecordingProfile(_livePath, _storage, supportsDirect: true);
            var coordinator = new SlotTransactionCoordinator(_storage, _guard);

            string expectedSha = null;
            var res = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot_1",
                LivePath = _livePath,
                Profile = directProfile,
                WriteCandidate = (path, marker) =>
                {
                    byte[] bytes = Encoding.UTF8.GetBytes("payload-v1:" + marker.TransactionId);
                    File.WriteAllBytes(path, bytes);
                    using var ms = new MemoryStream(bytes);
                    expectedSha = VerifiedFileIO.ComputeSha256(ms);
                },
                GetExpectedCandidateSha256 = () => expectedSha,
                ValidateCandidateWithSha = (string path, out string sha) =>
                {
                    sha = _storage.ComputeSha256(path);
                    return true;
                },
                ValidateSlot = _ => true
            });

            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(directProfile.WrittenStates, Is.EqualTo(new[]
            {
                SlotTransactionState.Prepared,
                SlotTransactionState.CandidateWritten,
                SlotTransactionState.Publishing,
                SlotTransactionState.Committed,
                SlotTransactionState.Cleaned
            }));

            var legacyProfile = new RecordingProfile(_livePath, _storage, supportsDirect: false);
            var res2 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot_1",
                LivePath = _livePath,
                Profile = legacyProfile,
                WriteCandidate = (path, marker) =>
                {
                    byte[] bytes = Encoding.UTF8.GetBytes("payload-v2:" + marker.TransactionId);
                    File.WriteAllBytes(path, bytes);
                    using var ms = new MemoryStream(bytes);
                    expectedSha = VerifiedFileIO.ComputeSha256(ms);
                },
                GetExpectedCandidateSha256 = () => expectedSha,
                ValidateCandidateWithSha = (string path, out string sha) =>
                {
                    sha = _storage.ComputeSha256(path);
                    return true;
                },
                ValidateSlot = _ => true
            });

            Assert.That(res2.Success, Is.True, res2.Error);
            Assert.That(legacyProfile.WrittenStates, Contains.Item(SlotTransactionState.CandidateValidated));
            Assert.That(res2.Journal.BaseCopyVerified, Is.True);
        }

        [Test]
        public void JournalValidator_AllowsDirectCandidateWrittenToPublishingWithStrictChecksAndForbidsBaseCopyRevert()
        {
            string baseSha = new string('a', 64);
            string candSha = new string('b', 64);
            var written = new SlotTransactionJournal
            {
                JournalSchemaVersion = 1,
                SlotId = "slot_1",
                TransactionId = "0123456789abcdef0123456789abcdef",
                SlotTransactionSequence = 2,
                State = SlotTransactionState.CandidateWritten,
                BaseLiveSha256 = baseSha,
                CandidateSha256 = candSha,
                BaseCopyVerified = true,
                TargetSaveSchemaVersion = 1
            };
            var pubValid = written.Copy();
            pubValid.State = SlotTransactionState.Publishing;
            pubValid.RollbackSha256 = baseSha;
            Assert.DoesNotThrow(() => SlotTransactionJournalValidator.ValidateTransition(written, pubValid));

            // Missing RollbackSha256 on existing base must fail
            var pubNoRb = written.Copy();
            pubNoRb.State = SlotTransactionState.Publishing;
            Assert.Throws<InvalidOperationException>(() => SlotTransactionJournalValidator.ValidateTransition(written, pubNoRb));

            // Introducing RollbackIntentSha256 on transition to Publishing must fail
            var pubIntent = pubValid.Copy();
            pubIntent.RollbackIntentSha256 = baseSha;
            Assert.Throws<InvalidOperationException>(() => SlotTransactionJournalValidator.ValidateTransition(written, pubIntent));

            // Reverting BaseCopyVerified true -> false must fail
            var pubRevertCopy = pubValid.Copy();
            pubRevertCopy.BaseCopyVerified = false;
            Assert.Throws<InvalidOperationException>(() => SlotTransactionJournalValidator.ValidateTransition(written, pubRevertCopy));
        }

        [Test]
        public void Recovery_PreparedWithoutBaseCopyVerified_RefusesToClaimForeignSameContentCandidate()
        {
            File.WriteAllText(_livePath, "base-live-content");
            string baseSha = _storage.ComputeSha256(_livePath);
            string txId = "fedcba9876543210fedcba9876543210";
            string candPath = SlotTransactionPaths.Candidate(_livePath, txId);
            // Foreign writer plants an identical copy of base at candidatePath without BaseCopyVerified=true.
            File.Copy(_livePath, candPath);

            var journalStore = new SlotTransactionJournalStore(_livePath, _storage);
            journalStore.Write(new SlotTransactionJournal
            {
                JournalSchemaVersion = 1,
                SlotId = "slot_1",
                TransactionId = txId,
                SlotTransactionSequence = 1,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                CandidateFileName = Path.GetFileName(candPath),
                RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(_livePath, txId)),
                BaseCopyVerified = false,
                TargetSaveSchemaVersion = 1
            });

            var recovery = new SlotTransactionRecovery(_storage, _guard);
            var recResult = recovery.Recover("slot_1", _livePath, _ => true);

            Assert.That(recResult.IsReadOnly, Is.True, "Unverified same-content candidate must trigger ReadOnly arbitration.");
            Assert.That(File.Exists(candPath), Is.True, "Foreign candidate must be preserved.");
            Assert.That(_guard.IsWriteAllowed("slot_1"), Is.False);
        }

        [Test]
        public void Recovery_PreparedWithBaseCopyVerified_AbortsAndRetiresOwnedBaseCopy()
        {
            File.WriteAllText(_livePath, "base-live-content");
            string baseSha = _storage.ComputeSha256(_livePath);
            string txId = "11223344556677881122334455667788";
            string candPath = SlotTransactionPaths.Candidate(_livePath, txId);
            File.Copy(_livePath, candPath);

            var journalStore = new SlotTransactionJournalStore(_livePath, _storage);
            journalStore.Write(new SlotTransactionJournal
            {
                JournalSchemaVersion = 1,
                SlotId = "slot_1",
                TransactionId = txId,
                SlotTransactionSequence = 1,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                CandidateFileName = Path.GetFileName(candPath),
                RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(_livePath, txId)),
                BaseCopyVerified = true,
                TargetSaveSchemaVersion = 1
            });

            var recovery = new SlotTransactionRecovery(_storage, _guard);
            var recResult = recovery.Recover("slot_1", _livePath, _ => true);

            Assert.That(recResult.Success, Is.True, recResult.Error);
            Assert.That(recResult.IsReadOnly, Is.False);
            Assert.That(File.Exists(candPath), Is.False);
            Assert.That(journalStore.Read().State, Is.EqualTo(SlotTransactionState.Aborted));
        }

        [Test]
        public void PublishingJournalBarrierFailure_ReReadsDiskJournalAndPreservesPublishingState()
        {
            File.WriteAllText(_livePath, "base-live-content");
            var profile = new RecordingProfile(_livePath, _storage, supportsDirect: true)
            {
                ThrowAfterPublishingWrite = true
            };
            var coordinator = new SlotTransactionCoordinator(_storage, _guard);

            string expectedSha = null;
            var res = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot_1",
                LivePath = _livePath,
                Profile = profile,
                DeferOnTransientIo = true,
                WriteCandidate = (path, marker) =>
                {
                    byte[] bytes = Encoding.UTF8.GetBytes("payload-v2:" + marker.TransactionId);
                    File.WriteAllBytes(path, bytes);
                    using var ms = new MemoryStream(bytes);
                    expectedSha = VerifiedFileIO.ComputeSha256(ms);
                },
                GetExpectedCandidateSha256 = () => expectedSha,
                ValidateCandidateWithSha = (string path, out string sha) =>
                {
                    sha = _storage.ComputeSha256(path);
                    return true;
                },
                ValidateSlot = _ => true
            });

            Assert.That(res.Success, Is.False);
            Assert.That(res.Status, Is.EqualTo(SlotTransactionStatus.Deferred));
            var diskJournal = profile.Read();
            Assert.That(diskJournal.State, Is.EqualTo(SlotTransactionState.Publishing),
                "Durable Publishing journal must not be overwritten with Aborted after barrier uncertainty.");
        }
    }
}
