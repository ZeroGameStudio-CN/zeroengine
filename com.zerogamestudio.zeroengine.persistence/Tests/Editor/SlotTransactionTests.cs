using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Persistence.Tests
{
    public sealed class SlotTransactionTests
    {
        private string _temporaryRoot;
        private FileSlotTransactionStorage _storage;

        [SetUp]
        public void SetUp()
        {
            _temporaryRoot = Path.Combine(
                Path.GetTempPath(),
                "ZeroEngine.SlotTransactionTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temporaryRoot);
            _storage = new FileSlotTransactionStorage();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_temporaryRoot))
                Directory.Delete(_temporaryRoot, recursive: true);
        }

        [Test]
        public void AfterCommitted_CanReadRetainedRollbackBeforeLeavingSlotGate()
        {
            string live = Path.Combine(_temporaryRoot, "post-hook.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);
            var request = new SlotTransactionRequest
            {
                SlotId = "post-hook", LivePath = live,
                WriteCandidate = (path, marker) => WriteDocument(path, "v1", marker),
                ValidateSlot = ValidateDocument
            };
            Assert.That(coordinator.Execute(request).Success, Is.True);
            byte[] expected = File.ReadAllBytes(live);
            byte[] observed = null;
            request.WriteCandidate = (path, marker) => WriteDocument(path, "v2", marker);
            request.AfterCommitted = () =>
            {
                var latest = new SlotTransactionJournalStore(live, _storage).Read();
                observed = File.ReadAllBytes(SlotTransactionPaths.ResolveSibling(live, latest.RollbackFileName));
            };
            Assert.That(coordinator.Execute(request).Success, Is.True);
            CollectionAssert.AreEqual(expected, observed);
        }

        [Test]
        public void IndexedLocks_RejectDifferentTargetsAndReleaseNestedOwnership()
        {
            var locks = new Core.IndexedSlotLocks(".fixture-");
            string first = Path.Combine(_temporaryRoot, "first");
            string other = Path.Combine(_temporaryRoot, "second");
            File.WriteAllText(first, "base");
            File.WriteAllText(other, "other");
            Assert.That(locks.TryAcquireSlotExclusiveLock(1, first, false, out var outer), Is.True);
            using (outer)
            {
                Assert.That(outer.HasCrossProcessExclusiveLock, Is.True);
                Assert.That(locks.TryAcquireSlotExclusiveLock(1, first, true, out var nested), Is.True);
                using (nested) Assert.That(nested.HasCrossProcessExclusiveLock, Is.True);
                Assert.That(locks.TryAcquireSlotExclusiveLock(1, other, true, out var denied), Is.True);
                using (denied) Assert.That(denied.HasCrossProcessExclusiveLock, Is.False);
                Assert.That(locks.IsCurrentThreadHoldingCrossProcessLock(1, first), Is.True);
            }
            Assert.That(locks.IsCurrentThreadHoldingCrossProcessLock(1, first), Is.False);
            using (File.Open(Path.Combine(_temporaryRoot, ".fixture-1.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }

        [Test]
        public void CreateCandidate_ExistingUnknownArtifactIsPreserved()
        {
            string live = Path.Combine(_temporaryRoot, "slot");
            File.WriteAllText(live, "base");
            string candidate = live + ".candidate";
            File.WriteAllText(candidate, "foreign");
            Assert.Throws<IOException>(() => _storage.CreateCandidateFromLive(live, candidate));
            Assert.That(File.ReadAllText(candidate), Is.EqualTo("foreign"));
            Assert.Throws<IOException>(() => _storage.CreateVerifiedRollback(live, candidate, replaceExisting: false));
            Assert.That(File.ReadAllText(candidate), Is.EqualTo("foreign"));
        }

        [Test]
        public void Coordinator_InitialAndSubsequentPublishes_VerifyDigestsIncrementSequenceAndPreserveRollback()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-0.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);

            SlotTransactionResult first = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-0",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                MetadataTag = "chapter-1",
                WriteCandidate = (path, marker) => WriteDocument(path, "payload-v1", marker),
                ValidateSlot = ValidateDocument
            });

            Assert.That(first.Success, Is.True, first.Error);
            Assert.That(first.Status, Is.EqualTo(SlotTransactionStatus.Committed));
            Assert.That(first.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(first.Journal.SlotTransactionSequence, Is.EqualTo(1L));
            Assert.That(first.Journal.BaseLiveSha256, Is.EqualTo(FileSlotTransactionStorage.MissingDigest));
            Assert.That(first.Journal.RollbackSha256, Is.EqualTo(FileSlotTransactionStorage.MissingDigest));
            Assert.That(first.Journal.CandidateSha256, Is.EqualTo(_storage.ComputeSha256(livePath)));
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("payload-v1"));
            Assert.That(ReadDocument(livePath).Marker.TransactionId, Is.EqualTo(first.Journal.TransactionId));
            Assert.That(
                _storage.EnumerateTransactionArtifacts(livePath).Where(p => p.EndsWith(".candidate")),
                Is.Empty);

            string v1Sha = first.Journal.CandidateSha256;

            SlotTransactionResult second = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-0",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                MetadataTag = "chapter-2",
                ReadLiveTransactionSequence = path => ReadDocument(path).Marker.SlotTransactionSequence,
                WriteCandidate = (path, marker) => WriteDocument(path, "payload-v2", marker),
                ValidateSlot = ValidateDocument
            });

            Assert.That(second.Success, Is.True, second.Error);
            Assert.That(second.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(second.Journal.SlotTransactionSequence, Is.EqualTo(2L));
            Assert.That(second.Journal.BaseLiveSha256, Is.EqualTo(v1Sha));
            Assert.That(second.Journal.RollbackSha256, Is.EqualTo(v1Sha));
            Assert.That(second.Journal.CandidateSha256, Is.EqualTo(_storage.ComputeSha256(livePath)));
            string secondRollback = SlotTransactionPaths.ResolveSibling(livePath, second.Journal.RollbackFileName);
            Assert.That(_storage.ComputeSha256(secondRollback), Is.EqualTo(v1Sha));

            SlotTransactionResult third = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-0",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                WriteCandidate = (path, marker) => WriteDocument(path, "payload-v3", marker),
                ValidateSlot = ValidateDocument
            });

            Assert.That(third.Success, Is.True, third.Error);
            Assert.That(third.Journal.SlotTransactionSequence, Is.EqualTo(3L));
            if (_storage.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename)
                Assert.That(File.Exists(secondRollback), Is.False, "superseded rollback should be pruned on handle-bound platforms");
            string thirdRollback = SlotTransactionPaths.ResolveSibling(livePath, third.Journal.RollbackFileName);
            Assert.That(_storage.ComputeSha256(thirdRollback), Is.EqualTo(second.Journal.CandidateSha256));
        }

        [Test]
        public void Coordinator_PrePublishFailure_AbortsCleanlyAndPreservesBaseLive()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-abort.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            var recovery = new SlotTransactionRecovery(_storage, gate);

            SlotTransactionResult baseline = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-abort",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "base-v1", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(baseline.Success, Is.True);
            byte[] baseBytes = File.ReadAllBytes(livePath);

            SlotTransactionResult aborted = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-abort",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "bad-candidate", marker),
                ValidateSlot = _ => false
            });

            Assert.That(aborted.Success, Is.False);
            Assert.That(aborted.Status, Is.EqualTo(SlotTransactionStatus.Deferred));
            Assert.That(aborted.Journal.State, Is.EqualTo(SlotTransactionState.Aborted));
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));
            Assert.That(gate.IsWriteAllowed("slot-abort"), Is.True);

            SlotTransactionRecoveryResult recovered = recovery.Recover("slot-abort", livePath, ValidateDocument);
            Assert.That(recovered.Success, Is.True);
            Assert.That(recovered.Decision.Action, Is.EqualTo(SlotRecoveryAction.AcceptLive));
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));
        }

        [TestCase(SlotTransactionState.Prepared)]
        [TestCase(SlotTransactionState.CandidateWritten)]
        [TestCase(SlotTransactionState.CandidateValidated)]
        public void Recovery_PrePublishStates_AbortCandidateKeepLive_AndRepeatedRecoveryIsIdempotent(
            SlotTransactionState interruptedState)
        {
            string livePath = Path.Combine(_temporaryRoot, $"slot-{interruptedState}.sav");
            string slotId = "slot-" + interruptedState;
            WriteDocument(livePath, "base-v1", new SlotTransactionMarker
            {
                SlotId = slotId,
                TransactionId = "tx-base",
                SlotTransactionSequence = 1,
                SaveSchemaVersion = 1
            });
            byte[] baseBytes = File.ReadAllBytes(livePath);
            string baseSha = _storage.ComputeSha256(livePath);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            string txId = "tx-interrupted";
            string candidatePath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candidatePath, "candidate-v2", new SlotTransactionMarker
            {
                SlotId = slotId,
                TransactionId = txId,
                SlotTransactionSequence = 2,
                BaseLiveSha256 = baseSha,
                SaveSchemaVersion = 1
            });
            string candidateSha = _storage.ComputeSha256(candidatePath);

            var journal = new SlotTransactionJournal
            {
                SlotId = slotId,
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 1,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candidatePath),
                RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(livePath, txId))
            };
            store.Write(journal);

            if (interruptedState >= SlotTransactionState.CandidateWritten)
            {
                journal.CandidateSha256 = candidateSha;
                journal.State = SlotTransactionState.CandidateWritten;
                journal.LastDurableStep = "CandidateWritten";
                store.Write(journal);
            }

            if (interruptedState >= SlotTransactionState.CandidateValidated)
            {
                journal.State = SlotTransactionState.CandidateValidated;
                journal.LastDurableStep = "CandidateValidated";
                store.Write(journal);
            }

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);

            SlotTransactionRecoveryResult first = recovery.Recover(slotId, livePath, ValidateDocument, ReadDocumentMarker);
            Assert.That(first.Success, Is.True, first.Error);
            Assert.That(first.Decision.Action, Is.EqualTo(SlotRecoveryAction.AbortCandidateKeepLive));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.Aborted));
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));
            Assert.That(gate.IsWriteAllowed(slotId), Is.True);

            SlotTransactionRecoveryResult second = recovery.Recover(slotId, livePath, ValidateDocument);
            Assert.That(second.Success, Is.True, second.Error);
            Assert.That(second.Decision.Action, Is.EqualTo(SlotRecoveryAction.AcceptLive));
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));
        }

        [TestCase(SlotTransactionState.Prepared, true, false, SlotRecoveryAction.AbortCandidateKeepLive)]
        [TestCase(SlotTransactionState.Publishing, true, false, SlotRecoveryAction.RetryCandidatePublish)]
        [TestCase(SlotTransactionState.Committed, true, true, SlotRecoveryAction.FinalizePublishedLive)]
        [TestCase(SlotTransactionState.Publishing, false, false, SlotRecoveryAction.RestoreRollback)]
        [TestCase(SlotTransactionState.RolledBack, true, false, SlotRecoveryAction.AcceptLive)]
        public void RecoveryResolver_ProtectsAnUnrecognizedJournalEvenWhenItsHashesMatch(
            SlotTransactionState state, bool liveValid, bool candidateIsLive, SlotRecoveryAction expectedV1)
        {
            string baseHash = new string('a', 64);
            string candidateHash = new string('b', 64);
            var evidence = new SlotRecoveryEvidence
            {
                Journal = new SlotTransactionJournal
                {
                    JournalSchemaVersion = 1,
                    State = state,
                    BaseLiveSha256 = baseHash,
                    CandidateSha256 = candidateHash
                },
                LiveSha256 = candidateIsLive ? candidateHash : baseHash,
                CandidateSha256 = candidateHash,
                RollbackSha256 = baseHash,
                LiveValid = liveValid,
                CandidateValid = true,
                RollbackValid = true
            };

            Assert.That(SlotTransactionRecoveryResolver.Resolve(evidence).Action, Is.EqualTo(expectedV1));
            foreach (int version in new[] { 0, 2 })
            {
                evidence.Journal.JournalSchemaVersion = version;
                Assert.That(SlotTransactionRecoveryResolver.Resolve(evidence).Action,
                    Is.EqualTo(SlotRecoveryAction.ProtectReadOnly), $"Journal version {version}, state {state}");
            }
        }

        [Test]
        public void Recovery_PublishingStateWithPublishedLive_FinalizesToCleaned_AndRepeatedRecoveryIsIdempotent()
        {
            string sourceDir = Path.Combine(_temporaryRoot, "source");
            string crashDir = Path.Combine(_temporaryRoot, "crash");
            Directory.CreateDirectory(sourceDir);
            Directory.CreateDirectory(crashDir);

            string sourceLive = Path.Combine(sourceDir, "slot-pub.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);

            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-pub",
                LivePath = sourceLive,
                WriteCandidate = (path, marker) => WriteDocument(path, "v1", marker),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            byte[] snapshotLive = null;
            byte[] snapshotJournal = null;
            byte[] snapshotRollback = null;
            string rollbackName = null;

            SlotTransactionResult second = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-pub",
                LivePath = sourceLive,
                WriteCandidate = (path, marker) => WriteDocument(path, "v2-published", marker),
                ValidateSlot = ValidateDocument,
                BeforeCommit = journal =>
                {
                    rollbackName = journal.RollbackFileName;
                    snapshotLive = File.ReadAllBytes(sourceLive);
                    snapshotJournal = File.ReadAllBytes(SlotTransactionPaths.Journal(sourceLive));
                    snapshotRollback = File.ReadAllBytes(SlotTransactionPaths.ResolveSibling(sourceLive, journal.RollbackFileName));
                }
            });
            Assert.That(second.Success, Is.True);

            string crashLive = Path.Combine(crashDir, "slot-pub.sav");
            File.WriteAllBytes(crashLive, snapshotLive);
            File.WriteAllBytes(SlotTransactionPaths.Journal(crashLive), snapshotJournal);
            File.WriteAllBytes(SlotTransactionPaths.ResolveSibling(crashLive, rollbackName), snapshotRollback);

            var recovery = new SlotTransactionRecovery(_storage);
            SlotTransactionRecoveryResult firstRecovery = recovery.Recover("slot-pub", crashLive, ValidateDocument);
            Assert.That(firstRecovery.Success, Is.True, firstRecovery.Error);
            Assert.That(firstRecovery.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            Assert.That(new SlotTransactionJournalStore(crashLive, _storage).Read().State, Is.EqualTo(SlotTransactionState.Cleaned));
            CollectionAssert.AreEqual(snapshotLive, File.ReadAllBytes(crashLive));

            SlotTransactionRecoveryResult secondRecovery = recovery.Recover("slot-pub", crashLive, ValidateDocument);
            Assert.That(secondRecovery.Success, Is.True, secondRecovery.Error);
            Assert.That(secondRecovery.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            CollectionAssert.AreEqual(snapshotLive, File.ReadAllBytes(crashLive));
        }

        [Test]
        public void Recovery_LegacyV1PublishingJournalWithoutSlotId_FinalizesWithoutChangingLiveBytes()
        {
            string livePath = Path.Combine(_temporaryRoot, "Slot_1.es3");
            WriteDocument(livePath, "v2-legacy-live", new SlotTransactionMarker
            {
                SlotIndex = 1,
                TransactionId = "legacy-tx-001",
                SlotTransactionSequence = 4,
                SaveSchemaVersion = 3
            });
            byte[] liveBytes = File.ReadAllBytes(livePath);
            string liveSha = _storage.ComputeSha256(livePath);
            string runHash = new string('a', 64);

            string rawV1Journal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotIndex\": 1,\n" +
                "  \"TransactionId\": \"legacy-tx-001\",\n" +
                "  \"SlotTransactionSequence\": 4,\n" +
                "  \"State\": 4,\n" +
                "  \"BaseLiveSha256\": \"<missing>\",\n" +
                $"  \"CandidateSha256\": \"{liveSha}\",\n" +
                "  \"RollbackSha256\": \"<missing>\",\n" +
                "  \"TargetSaveSchemaVersion\": 3,\n" +
                "  \"RunId\": \"run-1\",\n" +
                "  \"RunCommitSequence\": 7,\n" +
                $"  \"RunCommitHash\": \"{runHash}\",\n" +
                "  \"LastDurableStep\": \"Publishing\",\n" +
                "  \"CandidateFileName\": \"Slot_1.es3.txn.legacy-tx-001.candidate\",\n" +
                "  \"RollbackFileName\": \"Slot_1.es3.txn.legacy-tx-001.rollback\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawV1Journal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);

            SlotTransactionRecoveryResult mismatch = recovery.Recover("2", livePath, ValidateDocument);
            Assert.That(mismatch.IsReadOnly, Is.True);
            Assert.That(mismatch.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
            Assert.That(gate.IsWriteAllowed("2"), Is.False);

            SlotTransactionRecoveryResult matched = recovery.Recover("1", livePath, ValidateDocument);
            Assert.That(matched.Success, Is.True, matched.Error);
            Assert.That(matched.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            CollectionAssert.AreEqual(liveBytes, File.ReadAllBytes(livePath));
            SlotTransactionJournal finalized = new SlotTransactionJournalStore(livePath, _storage).Read();
            Assert.That(finalized.State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(finalized.SlotIndex, Is.EqualTo(1));
        }

        [Test]
        public void Recovery_PublishingStateWithUnchangedBaseAndValidCandidate_RetriesPublish()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-retry.sav");
            WriteDocument(livePath, "v1-base", null);
            string baseSha = _storage.ComputeSha256(livePath);

            string txId = "tx-retry";
            string candidatePath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candidatePath, "v2-candidate", null);
            string candidateSha = _storage.ComputeSha256(candidatePath);
            string rollbackPath = SlotTransactionPaths.Rollback(livePath, txId);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            WriteJournalUpToPublishing(store, "slot-retry", txId, 1, baseSha, candidateSha, baseSha, candidatePath, rollbackPath);

            var recovery = new SlotTransactionRecovery(_storage);
            SlotTransactionRecoveryResult result = recovery.Recover("slot-retry", livePath, ValidateDocument);

            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Decision.Action, Is.EqualTo(SlotRecoveryAction.RetryCandidatePublish));
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v2-candidate"));
            Assert.That(_storage.ComputeSha256(livePath), Is.EqualTo(candidateSha));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.Cleaned));
        }

        [Test]
        public void Recovery_PublishingStateWithCorruptLiveAndValidRollback_RestoresBaseBytes()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-rollback.sav");
            WriteDocument(livePath, "v1-base", null);
            byte[] baseBytes = File.ReadAllBytes(livePath);
            string baseSha = _storage.ComputeSha256(livePath);

            string txId = "tx-rollback";
            string rollbackPath = SlotTransactionPaths.Rollback(livePath, txId);
            File.Copy(livePath, rollbackPath);
            File.WriteAllText(livePath, "corrupted-live-json", new UTF8Encoding(false));

            string candidatePath = SlotTransactionPaths.Candidate(livePath, txId);
            var store = new SlotTransactionJournalStore(livePath, _storage);
            WriteJournalUpToPublishing(store, "slot-rollback", txId, 2, baseSha, new string('b', 64), baseSha, candidatePath, rollbackPath);

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            SlotTransactionRecoveryResult result = recovery.Recover("slot-rollback", livePath, ValidateDocument);

            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Decision.Action, Is.EqualTo(SlotRecoveryAction.RestoreRollback));
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.RolledBack));
            Assert.That(gate.IsWriteAllowed("slot-rollback"), Is.True);
        }

        [Test]
        public void Recovery_CorruptRollbackAndInvalidLive_ProtectsReadOnlyAndBlocksSaveSlotPipeline()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-corrupt.sav");
            WriteDocument(livePath, "v1-base", null);
            string baseSha = _storage.ComputeSha256(livePath);

            string txId = "tx-corrupt";
            string rollbackPath = SlotTransactionPaths.Rollback(livePath, txId);
            File.WriteAllText(rollbackPath, "tampered-rollback", new UTF8Encoding(false));
            File.WriteAllText(livePath, "corrupted-live", new UTF8Encoding(false));

            string candidatePath = SlotTransactionPaths.Candidate(livePath, txId);
            var store = new SlotTransactionJournalStore(livePath, _storage);
            WriteJournalUpToPublishing(store, "slot-1", txId, 1, baseSha, new string('c', 64), baseSha, candidatePath, rollbackPath);

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            var coordinator = new SlotTransactionCoordinator(_storage, gate);

            SlotTransactionRecoveryResult recovered = recovery.Recover("slot-1", livePath, ValidateDocument);
            Assert.That(recovered.Success, Is.False);
            Assert.That(recovered.IsReadOnly, Is.True);
            Assert.That(recovered.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
            Assert.That(gate.IsWriteAllowed("slot-1"), Is.False);

            SlotTransactionResult blockedTx = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-1",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "new", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(blockedTx.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));

            int captureCalls = 0;
            var participants = new SaveParticipantRegistry();
            participants.Register(new DelegateSaveParticipantAdapter("state", () => ++captureCalls, _ => { }));
            var backend = new InMemoryPipelineBackend();
            backend.Seed("slot-1", new SaveSlotPayload<string>(
                "slot-1",
                "meta",
                new Dictionary<string, object> { ["state"] = 1 }));
            var pipeline = new SaveSlotPipeline<string>(backend, participants, new SaveSlotPipelineOptions<string>
            {
                Gate = gate
            });

            SaveSlotResult saveBlocked = pipeline.SaveAsync("slot-1").GetAwaiter().GetResult();
            Assert.That(saveBlocked.Status, Is.EqualTo(SaveSlotOperationStatus.Blocked));
            Assert.That(captureCalls, Is.EqualTo(0));

            SaveSlotResult deleteBlocked = pipeline.DeleteAsync("slot-1").GetAwaiter().GetResult();
            Assert.That(deleteBlocked.Status, Is.EqualTo(SaveSlotOperationStatus.Blocked));
            Assert.That(backend.Contains("slot-1"), Is.True);

            SaveSlotLoadResult<string> loadAllowed = pipeline.LoadAsync("slot-1").GetAwaiter().GetResult();
            Assert.That(loadAllowed.Status, Is.EqualTo(SaveSlotOperationStatus.Loaded));

            gate.Clear("slot-1");
            SaveSlotResult saveAfterClear = pipeline.SaveAsync("slot-1").GetAwaiter().GetResult();
            Assert.That(saveAfterClear.Status, Is.EqualTo(SaveSlotOperationStatus.Saved));
            Assert.That(captureCalls, Is.EqualTo(1));
        }

        [Test]
        public void Coordinator_StaleWriterConflict_AbortsBeforePublishAndPreservesExternalLive()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-stale.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);

            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-stale",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "v1", marker),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            byte[] externalBytes = null;
            SlotTransactionResult conflicted = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-stale",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "v2-stale", marker),
                ValidateSlot = path =>
                {
                    if (path.EndsWith(".candidate", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteDocument(livePath, "external-v99", null);
                        externalBytes = File.ReadAllBytes(livePath);
                    }
                    return ValidateDocument(path);
                }
            });

            Assert.That(conflicted.Success, Is.False);
            Assert.That(conflicted.Status, Is.EqualTo(SlotTransactionStatus.Deferred));
            Assert.That(conflicted.Journal.State, Is.EqualTo(SlotTransactionState.Aborted));
            CollectionAssert.AreEqual(externalBytes, File.ReadAllBytes(livePath));
            StringAssert.Contains("stale writer conflict", conflicted.Error);
        }

        [Test]
        public void CoordinatorAndRecovery_UnjournaledOrphanArtifacts_CorruptJournal_AndPathTraversal_ProtectReadOnly()
        {
            string orphanLive = Path.Combine(_temporaryRoot, "slot-orphan.sav");
            WriteDocument(orphanLive, "v1", null);
            File.WriteAllText(SlotTransactionPaths.Candidate(orphanLive, "orphan-1"), "orphan", new UTF8Encoding(false));

            var orphanGate = new SlotWriteProtectionGate();
            var orphanRecovery = new SlotTransactionRecovery(_storage, orphanGate);
            var orphanCoordinator = new SlotTransactionCoordinator(_storage, orphanGate);

            SlotTransactionRecoveryResult orphanRecResult = orphanRecovery.Recover("slot-orphan", orphanLive, ValidateDocument);
            Assert.That(orphanRecResult.IsReadOnly, Is.True);
            Assert.That(orphanRecResult.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
            Assert.That(orphanGate.IsWriteAllowed("slot-orphan"), Is.False);

            orphanGate.Clear("slot-orphan");
            SlotTransactionResult orphanCoordResult = orphanCoordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-orphan",
                LivePath = orphanLive,
                WriteCandidate = (path, marker) => WriteDocument(path, "v2", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(orphanCoordResult.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));

            string corruptLive = Path.Combine(_temporaryRoot, "slot-bad-journal.sav");
            WriteDocument(corruptLive, "v1", null);
            File.WriteAllText(SlotTransactionPaths.Journal(corruptLive), "{not-valid-json", new UTF8Encoding(false));
            var corruptGate = new SlotWriteProtectionGate();
            Assert.That(
                new SlotTransactionRecovery(_storage, corruptGate).Recover("slot-bad", corruptLive, ValidateDocument).IsReadOnly,
                Is.True);
            corruptGate.Clear("slot-bad");
            Assert.That(
                new SlotTransactionCoordinator(_storage, corruptGate).Execute(new SlotTransactionRequest
                {
                    SlotId = "slot-bad",
                    LivePath = corruptLive,
                    WriteCandidate = (path, marker) => WriteDocument(path, "v2", marker),
                    ValidateSlot = ValidateDocument
                }).Status,
                Is.EqualTo(SlotTransactionStatus.ReadOnly));

            string traversalLive = Path.Combine(_temporaryRoot, "sub", "slot-traversal.sav");
            Directory.CreateDirectory(Path.GetDirectoryName(traversalLive));
            WriteDocument(traversalLive, "v1", null);
            var traversalJournal = new SlotTransactionJournal
            {
                SlotId = "slot-trav",
                TransactionId = "tx-trav",
                SlotTransactionSequence = 1,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = _storage.ComputeSha256(traversalLive),
                CandidateFileName = "..\\outside.candidate",
                RollbackFileName = "slot-traversal.sav.txn.tx-trav.rollback"
            };
            File.WriteAllText(
                SlotTransactionPaths.Journal(traversalLive),
                JsonUtility.ToJson(traversalJournal),
                new UTF8Encoding(false));

            SlotTransactionRecoveryResult travResult = new SlotTransactionRecovery(_storage)
                .Recover("slot-trav", traversalLive, ValidateDocument);
            Assert.That(travResult.IsReadOnly, Is.True);
            Assert.That(travResult.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
        }

        [Test]
        public void Recovery_CleanedJournalSupersededByNewerMarker_ArchivesAndRetiresEvidence_AndHonorsSchemaPolicy()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-retire.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);

            SlotTransactionResult tx1 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-retire",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                WriteCandidate = (path, marker) => WriteDocument(path, "v1", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx1.Success, Is.True);

            SlotTransactionResult tx2 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-retire",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                WriteCandidate = (path, marker) => WriteDocument(path, "v2", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx2.Success, Is.True);

            // Simulate a newer live document carrying a valid higher-sequence marker while
            // txn 2's Cleaned journal and rollback still sit on disk.
            string tx2Sha = _storage.ComputeSha256(livePath);
            WriteDocument(livePath, "v3-superseded", new SlotTransactionMarker
            {
                SlotId = "slot-retire",
                TransactionId = "tx-3",
                SlotTransactionSequence = tx2.Journal.SlotTransactionSequence + 1L,
                BaseLiveSha256 = tx2Sha,
                SaveSchemaVersion = 2
            });
            byte[] v3Bytes = File.ReadAllBytes(livePath);

            SlotTransactionRecoveryResult unsupportedSchema = new SlotTransactionRecovery(
                _storage,
                options: new SlotRecoveryOptions
                {
                    IsSchemaVersionSupported = version => version == 99
                }).Recover("slot-retire", livePath, ValidateDocument, ReadLiveMarker);
            Assert.That(unsupportedSchema.IsReadOnly, Is.True);
            Assert.That(unsupportedSchema.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));

            string recoveryRoot = Path.Combine(_temporaryRoot, "SaveRecovery");
            Directory.CreateDirectory(recoveryRoot);
            string oldArchive1 = Path.Combine(recoveryRoot, "slot-retire_CompletedTransaction_20200101T000000000Z_old1");
            string oldArchive2 = Path.Combine(recoveryRoot, "slot-retire_CompletedTransaction_20200102T000000000Z_old2");
            Directory.CreateDirectory(oldArchive1);
            Directory.CreateDirectory(oldArchive2);
            Directory.SetLastWriteTimeUtc(oldArchive1, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Directory.SetLastWriteTimeUtc(oldArchive2, new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));

            SlotTransactionRecoveryResult retired = new SlotTransactionRecovery(
                _storage,
                options: new SlotRecoveryOptions
                {
                    IsSchemaVersionSupported = version => version == 2,
                    CompletedEvidenceRetentionCount = 2
                }).Recover("slot-retire", livePath, ValidateDocument, ReadLiveMarker);

            Assert.That(retired.Success, Is.True, retired.Error);
            Assert.That(retired.Decision.Action, Is.EqualTo(SlotRecoveryAction.RetireCompletedEvidence));
            CollectionAssert.AreEqual(v3Bytes, File.ReadAllBytes(livePath));
            Assert.That(_storage.EnumerateTransactionArtifacts(livePath), Is.Empty);

            string[] archivedDirs = Directory.GetDirectories(recoveryRoot, "slot-retire_CompletedTransaction_*");
            Assert.That(archivedDirs.Length, Is.EqualTo(2), "retention should prune older archives beyond 2");
            string newestArchive = archivedDirs
                .OrderByDescending(path => path, StringComparer.Ordinal)
                .First();
            Assert.That(File.Exists(Path.Combine(newestArchive, Path.GetFileName(livePath))), Is.True);
            Assert.That(File.Exists(Path.Combine(newestArchive, Path.GetFileName(SlotTransactionPaths.Journal(livePath)))), Is.True);
        }

        [Test]
        public void JournalStore_RejectsIllegalStateTransitionsAndSequenceRegressions()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-store.sav");
            var store = new SlotTransactionJournalStore(livePath, _storage);

            Assert.Throws<InvalidOperationException>(() => store.Write(new SlotTransactionJournal
            {
                SlotId = "slot-store",
                TransactionId = "tx-1",
                SlotTransactionSequence = 1,
                State = SlotTransactionState.CandidateWritten
            }));

            var tx1 = new SlotTransactionJournal
            {
                SlotId = "slot-store",
                TransactionId = "tx-1",
                SlotTransactionSequence = 5,
                State = SlotTransactionState.Prepared
            };
            store.Write(tx1);

            tx1.State = SlotTransactionState.Publishing;
            Assert.Throws<InvalidOperationException>(() => store.Write(tx1));

            tx1.State = SlotTransactionState.CandidateWritten;
            tx1.SlotTransactionSequence = 6;
            Assert.Throws<InvalidOperationException>(() => store.Write(tx1));

            tx1.SlotTransactionSequence = 5;
            tx1.State = SlotTransactionState.CandidateWritten;
            store.Write(tx1);
            tx1.State = SlotTransactionState.CandidateValidated;
            store.Write(tx1);
            tx1.State = SlotTransactionState.Publishing;
            store.Write(tx1);

            Assert.Throws<InvalidOperationException>(() => store.Write(new SlotTransactionJournal
            {
                SlotId = "slot-store",
                TransactionId = "tx-2",
                SlotTransactionSequence = 6,
                State = SlotTransactionState.Prepared
            }));

            tx1.State = SlotTransactionState.Committed;
            store.Write(tx1);
            tx1.State = SlotTransactionState.Cleaned;
            store.Write(tx1);

            Assert.Throws<InvalidOperationException>(() => store.Write(new SlotTransactionJournal
            {
                SlotId = "slot-store",
                TransactionId = "tx-2",
                SlotTransactionSequence = 5,
                State = SlotTransactionState.Prepared
            }));
        }

        [Test]
        public void Coordinator_ConcurrentExecutionOnSameSlot_ReturnsBusyWithoutCorruptingActiveTransaction()
        {
            string live1 = Path.Combine(_temporaryRoot, "slot-1.sav");
            string live2 = Path.Combine(_temporaryRoot, "slot-2.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);

            using (var entered = new ManualResetEventSlim(false))
            using (var release = new ManualResetEventSlim(false))
            {
                Task<SlotTransactionResult> firstTask = Task.Run(() => coordinator.Execute(new SlotTransactionRequest
                {
                    SlotId = "slot-1",
                    LivePath = live1,
                    WriteCandidate = (path, marker) =>
                    {
                        entered.Set();
                        Assert.That(release.Wait(TimeSpan.FromSeconds(5)), Is.True);
                        WriteDocument(path, "slot-1-committed", marker);
                    },
                    ValidateSlot = ValidateDocument
                }));

                Assert.That(entered.Wait(TimeSpan.FromSeconds(5)), Is.True);

                SlotTransactionResult busy = coordinator.Execute(new SlotTransactionRequest
                {
                    SlotId = "slot-1",
                    LivePath = live1,
                    WriteCandidate = (path, marker) => WriteDocument(path, "slot-1-competing", marker),
                    ValidateSlot = ValidateDocument
                });
                Assert.That(busy.Status, Is.EqualTo(SlotTransactionStatus.Busy));

                SlotTransactionResult otherSlot = coordinator.Execute(new SlotTransactionRequest
                {
                    SlotId = "slot-2",
                    LivePath = live2,
                    WriteCandidate = (path, marker) => WriteDocument(path, "slot-2-committed", marker),
                    ValidateSlot = ValidateDocument
                });
                Assert.That(otherSlot.Success, Is.True);

                release.Set();
                SlotTransactionResult first = firstTask.GetAwaiter().GetResult();
                Assert.That(first.Success, Is.True, first.Error);
                Assert.That(ReadDocument(live1).Payload, Is.EqualTo("slot-1-committed"));
            }
        }

        [Test]
        public void Recovery_ContradictoryRollbackDigestOrZeroSequence_ProtectsReadOnlyBeforeMutatingLive()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-bad-evidence.sav");
            WriteDocument(livePath, "v1-base", null);
            byte[] baseBytes = File.ReadAllBytes(livePath);
            string baseSha = _storage.ComputeSha256(livePath);

            string txId = "tx-bad-rb";
            string candidatePath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candidatePath, "v2-candidate", null);
            string candidateSha = _storage.ComputeSha256(candidatePath);

            var badRollbackJournal = new SlotTransactionJournal
            {
                JournalSchemaVersion = 1,
                SlotId = "slot-bad-evidence",
                TransactionId = txId,
                SlotTransactionSequence = 3,
                State = SlotTransactionState.Publishing,
                BaseLiveSha256 = baseSha,
                CandidateSha256 = candidateSha,
                RollbackSha256 = new string('f', 64),
                TargetSaveSchemaVersion = 1,
                CandidateFileName = Path.GetFileName(candidatePath),
                RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(livePath, txId))
            };
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), JsonUtility.ToJson(badRollbackJournal), new UTF8Encoding(false));

            SlotTransactionRecoveryResult mismatchResult = new SlotTransactionRecovery(_storage)
                .Recover("slot-bad-evidence", livePath, ValidateDocument);
            Assert.That(mismatchResult.Success, Is.False);
            Assert.That(mismatchResult.IsReadOnly, Is.True);
            Assert.That(mismatchResult.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));

            var zeroSeqJournal = badRollbackJournal.Copy();
            zeroSeqJournal.RollbackSha256 = baseSha;
            zeroSeqJournal.SlotTransactionSequence = 0;
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), JsonUtility.ToJson(zeroSeqJournal), new UTF8Encoding(false));

            SlotTransactionRecoveryResult zeroSeqResult = new SlotTransactionRecovery(_storage)
                .Recover("slot-bad-evidence", livePath, ValidateDocument);
            Assert.That(zeroSeqResult.Success, Is.False);
            Assert.That(zeroSeqResult.IsReadOnly, Is.True);
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));
        }

        [Test]
        public void Recovery_InterruptedRollbackAfterRestoringBase_FinalizesRolledBackWithoutLockout()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-interrupted-rb.sav");
            WriteDocument(livePath, "v1-base", null);
            byte[] baseBytes = File.ReadAllBytes(livePath);
            string baseSha = _storage.ComputeSha256(livePath);

            string txId = "tx-interrupted-rb";
            string rollbackPath = SlotTransactionPaths.Rollback(livePath, txId);
            File.Copy(livePath, rollbackPath);
            string candidateSha = new string('b', 64);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            WriteJournalUpToPublishing(
                store,
                "slot-rb",
                txId,
                2,
                baseSha,
                candidateSha,
                baseSha,
                SlotTransactionPaths.Candidate(livePath, txId),
                rollbackPath);
            SlotTransactionJournal committed = store.Read();
            committed.State = SlotTransactionState.Committed;
            committed.LastDurableStep = "Committed";
            store.Write(committed);

            // External overwrite with base bytes WITHOUT RollbackIntentSha256 must stay fail-closed.
            SlotTransactionRecoveryResult withoutIntent = new SlotTransactionRecovery(_storage)
                .Recover("slot-rb", livePath, ValidateDocument);
            Assert.That(withoutIntent.IsReadOnly, Is.True);
            Assert.That(withoutIntent.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));

            // Simulate crash AFTER RollbackIntentSha256 was persisted and base bytes restored,
            // BEFORE RolledBack state was persisted.
            committed.RollbackIntentSha256 = baseSha;
            committed.LastDurableStep = "StartupRollbackIntent";
            store.Write(committed);

            var gate = new SlotWriteProtectionGate();
            gate.Protect("slot-rb", SlotWriteBlockReason.ReadOnlyRecoveryAmbiguous, "prior-interrupted");
            SlotTransactionRecoveryResult resumed = new SlotTransactionRecovery(_storage, gate)
                .Recover("slot-rb", livePath, ValidateDocument);
            Assert.That(resumed.Success, Is.True, resumed.Error);
            Assert.That(resumed.Decision.Action, Is.EqualTo(SlotRecoveryAction.RestoreRollback));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.RolledBack));
            Assert.That(gate.IsWriteAllowed("slot-rb"), Is.True);
            CollectionAssert.AreEqual(baseBytes, File.ReadAllBytes(livePath));

            SlotTransactionRecoveryResult reopen = new SlotTransactionRecovery(_storage, gate)
                .Recover("slot-rb", livePath, ValidateDocument);
            Assert.That(reopen.Success, Is.True, reopen.Error);
            Assert.That(reopen.Decision.Action, Is.EqualTo(SlotRecoveryAction.AcceptLive));
        }

        [Test]
        public void RecoveryResolver_MatchesCompletedChecksSchemaAndUnjournaledArtifacts_AndAllowsForwardSchemaSupersede()
        {
            string baseSha = new string('1', 64);
            string candSha = new string('2', 64);
            string liveSha = new string('3', 64);
            var cleanedJournal = new SlotTransactionJournal
            {
                JournalSchemaVersion = 1,
                SlotId = "slot-sym",
                TransactionId = "tx-10",
                SlotTransactionSequence = 10,
                State = SlotTransactionState.Cleaned,
                BaseLiveSha256 = baseSha,
                CandidateSha256 = candSha,
                TargetSaveSchemaVersion = 4
            };
            var sameMarker = new SlotTransactionMarker
            {
                MarkerSchemaVersion = 1,
                SlotId = "slot-sym",
                TransactionId = "tx-10",
                SlotTransactionSequence = 10,
                BaseLiveSha256 = baseSha,
                SaveSchemaVersion = 4
            };

            // Same-tx marker with unjournaled artifacts must fail closed.
            SlotRecoveryDecision withUnjournaled = SlotTransactionRecoveryResolver.Resolve(new SlotRecoveryEvidence
            {
                Journal = cleanedJournal,
                HasUnjournaledArtifacts = true,
                LiveSha256 = liveSha,
                LiveValid = true,
                LiveTransactionMarker = sameMarker
            });
            Assert.That(withUnjournaled.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));

            // Same-tx marker with unsupported schema must fail closed.
            SlotRecoveryDecision unsupportedSame = SlotTransactionRecoveryResolver.Resolve(
                new SlotRecoveryEvidence
                {
                    Journal = cleanedJournal,
                    LiveSha256 = liveSha,
                    LiveValid = true,
                    LiveTransactionMarker = sameMarker
                },
                new SlotRecoveryOptions { IsSchemaVersionSupported = v => v == 5 });
            Assert.That(unsupportedSame.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));

            // Forward schema upgrade (v4 Cleaned journal superseded by supported v5 marker) retires cleanly.
            var upgradedMarker = new SlotTransactionMarker
            {
                MarkerSchemaVersion = 1,
                SlotId = "slot-sym",
                TransactionId = "tx-11",
                SlotTransactionSequence = 11,
                BaseLiveSha256 = candSha,
                SaveSchemaVersion = 5
            };
            SlotRecoveryDecision forwardUpgraded = SlotTransactionRecoveryResolver.Resolve(
                new SlotRecoveryEvidence
                {
                    Journal = cleanedJournal,
                    LiveSha256 = liveSha,
                    LiveValid = true,
                    LiveTransactionMarker = upgradedMarker
                },
                new SlotRecoveryOptions { IsSchemaVersionSupported = v => v >= 1 && v <= 5 });
            Assert.That(forwardUpgraded.Action, Is.EqualTo(SlotRecoveryAction.RetireCompletedEvidence));
        }

        [Test]
        public void RecoveryResolver_MatchesUpperCaseSha256Digests()
        {
            string lowerBase = new string('a', 64);
            string upperBase = new string('A', 64);
            string lowerCand = new string('b', 64);
            string upperCand = new string('B', 64);

            SlotRecoveryDecision decision = SlotTransactionRecoveryResolver.Resolve(new SlotRecoveryEvidence
            {
                Journal = new SlotTransactionJournal
                {
                    JournalSchemaVersion = 1,
                    SlotId = "slot-case",
                    TransactionId = "tx-case",
                    SlotTransactionSequence = 1,
                    State = SlotTransactionState.Publishing,
                    BaseLiveSha256 = upperBase,
                    CandidateSha256 = upperCand,
                    RollbackSha256 = lowerBase,
                    TargetSaveSchemaVersion = 1
                },
                LiveSha256 = lowerCand,
                LiveValid = true
            });
            Assert.That(decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
        }

        [Test]
        public void JournalStore_RejectsAbortedToRolledBackAndInPlaceEvidenceMutation()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-immut.sav");
            var store = new SlotTransactionJournalStore(livePath, _storage);
            var tx = new SlotTransactionJournal
            {
                SlotId = "slot-immut",
                TransactionId = "tx-immut",
                SlotTransactionSequence = 1,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = new string('a', 64),
                TargetSaveSchemaVersion = 2
            };
            store.Write(tx);

            var mutatedBase = tx.Copy();
            mutatedBase.BaseLiveSha256 = new string('9', 64);
            Assert.Throws<InvalidOperationException>(() => store.Write(mutatedBase));

            tx.State = SlotTransactionState.Aborted;
            store.Write(tx);

            var illegalRollback = tx.Copy();
            illegalRollback.State = SlotTransactionState.RolledBack;
            Assert.Throws<InvalidOperationException>(() => store.Write(illegalRollback));
        }

        [Test]
        public void Coordinator_PostCommitCleanedFailure_DoesNotRollbackCommittedLive()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-post-commit.sav");
            var failingStorage = new FailCleanedWriteStorage(_storage);
            var coordinator = new SlotTransactionCoordinator(failingStorage);

            SlotTransactionResult result = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-post-commit",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "must-stay-committed", marker),
                ValidateSlot = ValidateDocument
            });

            Assert.That(failingStorage.InjectedFailure, Is.True);
            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Status, Is.EqualTo(SlotTransactionStatus.Committed));
            Assert.That(result.Journal.State, Is.EqualTo(SlotTransactionState.Committed));
            Assert.That(File.Exists(livePath), Is.True);
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("must-stay-committed"));
            Assert.That(new SlotTransactionJournalStore(livePath, _storage).Read().State, Is.EqualTo(SlotTransactionState.Committed));
        }

        [Test]
        public void Coordinator_BeforePublishExternalLiveOrHardProtection_NeverDeletesForeignLiveOrClearsNewProtection()
        {
            // Case 1: Missing base, external actor writes live during BeforePublish.
            string livePath = Path.Combine(_temporaryRoot, "slot-foreign.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            byte[] foreignBytes = null;

            SlotTransactionResult foreignResult = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-foreign",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "our-candidate", marker),
                ValidateSlot = ValidateDocument,
                BeforePublish = _ =>
                {
                    WriteDocument(livePath, "foreign-writer-v1", null);
                    foreignBytes = File.ReadAllBytes(livePath);
                }
            });

            Assert.That(foreignResult.Success, Is.False);
            Assert.That(foreignResult.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            CollectionAssert.AreEqual(foreignBytes, File.ReadAllBytes(livePath));

            // Case 2: Hard protection raised during AfterPrepared blocks publish and is NOT cleared.
            string protectedLive = Path.Combine(_temporaryRoot, "slot-hard-prot.sav");
            var hardGate = new SlotWriteProtectionGate();
            var hardCoord = new SlotTransactionCoordinator(_storage, hardGate);

            SlotTransactionResult blockedResult = hardCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-hard-prot",
                LivePath = protectedLive,
                AllowProtectedSlotWrite = true,
                WriteCandidate = (path, marker) => WriteDocument(path, "should-not-publish", marker),
                ValidateSlot = ValidateDocument,
                AfterPrepared = _ => hardGate.Protect(
                    "slot-hard-prot",
                    SlotWriteBlockReason.ReadOnlyUnknownSchema,
                    "future-schema-detected")
            });

            Assert.That(blockedResult.Success, Is.False);
            Assert.That(blockedResult.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(protectedLive), Is.False);
            Assert.That(hardGate.TryGetProtection("slot-hard-prot", out SlotWriteProtection active), Is.True);
            Assert.That(active.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyUnknownSchema));
        }

        [Test]
        public void Coordinator_MaxSequenceOverflow_ReturnsFailedWithoutWrapping()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-overflow.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);
            SlotTransactionResult result = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-overflow",
                LivePath = livePath,
                MinimumTransactionSequence = long.MaxValue,
                WriteCandidate = (path, marker) => WriteDocument(path, "never", marker),
                ValidateSlot = ValidateDocument
            });

            Assert.That(result.Success, Is.False);
            Assert.That(result.Status, Is.EqualTo(SlotTransactionStatus.Failed));
        }

        [Test]
        public void Recovery_NoJournal_DoesNotClearUnrelatedIntegrityProtection()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-keep-guard.sav");
            WriteDocument(livePath, "valid-base", null);
            var gate = new SlotWriteProtectionGate();
            gate.Protect("slot-keep-guard", SlotWriteBlockReason.ReadOnlyIntegrityFailure, "unrelated-integrity-guard");

            SlotTransactionRecoveryResult recovered = new SlotTransactionRecovery(_storage, gate)
                .Recover("slot-keep-guard", livePath, ValidateDocument);
            Assert.That(recovered.Success, Is.True);
            Assert.That(gate.TryGetProtection("slot-keep-guard", out SlotWriteProtection remaining), Is.True);
            Assert.That(remaining.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyIntegrityFailure));
        }

        private sealed class FailCleanedWriteStorage : ISlotTransactionStorage
        {
            private readonly ISlotTransactionStorage _inner;
            public bool InjectedFailure { get; private set; }

            public FailCleanedWriteStorage(ISlotTransactionStorage inner)
            {
                _inner = inner;
            }

            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
            public SlotStorageOperationResult PersistFile(string path) => _inner.PersistFile(path);
            public SlotStorageOperationResult PersistDirectoryIfSupported(string directoryPath) => _inner.PersistDirectoryIfSupported(directoryPath);
            public string CreateVerifiedRollback(string livePath, string rollbackPath) => _inner.CreateVerifiedRollback(livePath, rollbackPath);
            public void ReplaceLiveWithBackup(string candidatePath, string livePath, string rollbackPath) => _inner.ReplaceLiveWithBackup(candidatePath, livePath, rollbackPath);
            public bool RestoreVerifiedRollback(string rollbackPath, string livePath, string expectedSha256) => _inner.RestoreVerifiedRollback(rollbackPath, livePath, expectedSha256);
            public string ComputeSha256(string path) => _inner.ComputeSha256(path);
            public string Quarantine(string path, string reason) => _inner.Quarantine(path, reason);
            public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath) => _inner.EnumerateTransactionArtifacts(livePath);
            public bool FileExists(string path) => _inner.FileExists(path);
            public void DeleteFile(string path) => _inner.DeleteFile(path);

            public Stream OpenReadback(string path)
            {
                if (!InjectedFailure &&
                    path != null &&
                    path.EndsWith(SlotTransactionPaths.JournalSuffix, StringComparison.OrdinalIgnoreCase) &&
                    _inner.FileExists(path))
                {
                    string json = File.ReadAllText(SlotTransactionPaths.ToFileAccessPath(path), Encoding.UTF8);
                    var journal = JsonUtility.FromJson<SlotTransactionJournal>(json);
                    if (journal != null && journal.State == SlotTransactionState.Committed)
                    {
                        InjectedFailure = true;
                        throw new IOException("Injected post-commit Cleaned journal read fault.");
                    }
                }
                return _inner.OpenReadback(path);
            }
        }

        private static void WriteJournalUpToPublishing(
            SlotTransactionJournalStore store,
            string slotId,
            string txId,
            long sequence,
            string baseSha,
            string candidateSha,
            string rollbackSha,
            string candidatePath,
            string rollbackPath)
        {
            var journal = new SlotTransactionJournal
            {
                SlotId = slotId,
                TransactionId = txId,
                SlotTransactionSequence = sequence,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 1,
                CandidateFileName = Path.GetFileName(candidatePath),
                RollbackFileName = Path.GetFileName(rollbackPath)
            };
            store.Write(journal);

            journal.CandidateSha256 = candidateSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);

            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);

            journal.RollbackSha256 = rollbackSha;
            journal.State = SlotTransactionState.Publishing;
            journal.LastDurableStep = "Publishing";
            store.Write(journal);
        }

        [Test]
        public void CoordinatorAndRecovery_C3_ForeignFileAtCandidatePath_IsPreservedAndProtectedReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-c3-foreign.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            string foreignPath = null;
            byte[] foreignBytes = Encoding.UTF8.GetBytes("foreign-actor-precious-data");
            SlotTransactionResult res = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3",
                LivePath = livePath,
                AfterPrepared = j =>
                {
                    foreignPath = SlotTransactionPaths.ResolveSibling(livePath, j.CandidateFileName);
                    File.WriteAllBytes(foreignPath, foreignBytes);
                },
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            });

            Assert.That(res.Success, Is.False);
            Assert.That(res.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(foreignPath), Is.True, "Coordinator must never delete a pre-existing foreign file at candidatePath.");
            CollectionAssert.AreEqual(foreignBytes, File.ReadAllBytes(foreignPath));

            // Restart recovery must ALSO refuse to adopt/delete the foreign file!
            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-c3", livePath, ValidateDocument, ReadDocumentMarker);
            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            // C3-R1: Race AFTER FileExists check (external WriteCandidate using FileMode.CreateNew throws ordinary IOException!)
            // Coordinator must NOT claim ownership or delete the raced foreign file!
            string raceLive = Path.Combine(_temporaryRoot, "slot-c3-race.sav");
            var raceGate = new SlotWriteProtectionGate();
            var raceCoord = new SlotTransactionCoordinator(_storage, raceGate);
            string racedForeignPath = null;
            byte[] racedBytes = Encoding.UTF8.GetBytes("raced-foreign-file");
            SlotTransactionResult raceRes = raceCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3-race",
                LivePath = raceLive,
                SkipCopyLiveToCandidate = true,
                WriteCandidate = (p, m) =>
                {
                    racedForeignPath = p;
                    File.WriteAllBytes(p, racedBytes); // simulates another actor racing before CreateNew
                    using var fs = new FileStream(p, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                },
                ValidateSlot = ValidateDocument
            });
            Assert.That(raceRes.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(racedForeignPath), Is.True, "Raced foreign file colliding with CreateNew must NEVER be deleted.");
            CollectionAssert.AreEqual(racedBytes, File.ReadAllBytes(racedForeignPath));

            // C4: Candidate replaced during BeforePublish must NOT be promoted to live!
            string c4Live = Path.Combine(_temporaryRoot, "slot-c4-tamper.sav");
            var c4Gate = new SlotWriteProtectionGate();
            var c4Coord = new SlotTransactionCoordinator(_storage, c4Gate);
            Assert.That(c4Coord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c4",
                LivePath = c4Live,
                WriteCandidate = (p, m) => WriteDocument(p, "original-v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);
            byte[] originalV1Bytes = File.ReadAllBytes(c4Live);
            string tamperedCandPath = null;
            byte[] rogueCandBytes = null;
            SlotTransactionResult c4Res = c4Coord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c4",
                LivePath = c4Live,
                WriteCandidate = (p, m) => WriteDocument(p, "valid-v2", m),
                ValidateSlot = ValidateDocument,
                BeforePublish = j =>
                {
                    tamperedCandPath = SlotTransactionPaths.ResolveSibling(c4Live, j.CandidateFileName);
                    WriteDocument(tamperedCandPath, "rogue-unvalidated-B", null);
                    rogueCandBytes = File.ReadAllBytes(tamperedCandPath);
                }
            });
            Assert.That(c4Res.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            CollectionAssert.AreEqual(originalV1Bytes, File.ReadAllBytes(c4Live), "Live must remain original v1; rogue candidate B must NEVER be promoted.");
            CollectionAssert.AreEqual(rogueCandBytes, File.ReadAllBytes(tamperedCandPath), "Rogue candidate B must be preserved for arbitration.");
        }

        [Test]
        public void Coordinator_I3_ExternalLiveChangeDuringBeforePublishWithDeferOnTransientIo_ProtectsReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-i3-conflict.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i3",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            byte[] externalBytes = null;
            SlotTransactionResult res = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i3",
                LivePath = livePath,
                DeferOnTransientIo = true,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument,
                BeforePublish = _ =>
                {
                    WriteDocument(livePath, "external-v99", null);
                    externalBytes = File.ReadAllBytes(livePath);
                }
            });

            Assert.That(res.Success, Is.False);
            Assert.That(res.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly), "Stale writer conflict after Publishing must NOT be misclassified as transient Deferred.");
            CollectionAssert.AreEqual(externalBytes, File.ReadAllBytes(livePath));
        }

        [Test]
        public void Recovery_I2_DefaultFinalizePublishedLive_VerifiesRollbackBeforeCleaned()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-i2-rb.sav");
            var coordinator = new SlotTransactionCoordinator(_storage);
            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i2",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            byte[] snapLive = null, snapJournal = null;
            string rbName = null;
            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i2",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument,
                BeforeCommit = j =>
                {
                    rbName = j.RollbackFileName;
                    snapLive = File.ReadAllBytes(livePath);
                    snapJournal = File.ReadAllBytes(SlotTransactionPaths.Journal(livePath));
                }
            }).Success, Is.True);

            // Crash state: keep exact filename slot-i2-rb.sav so journal role validation passes and genuinely hits FinalizePublishedLive!
            string crashDir = Path.Combine(_temporaryRoot, "i2-crash");
            Directory.CreateDirectory(crashDir);
            string crashLive = Path.Combine(crashDir, "slot-i2-rb.sav");
            File.WriteAllBytes(crashLive, snapLive);
            File.WriteAllBytes(SlotTransactionPaths.Journal(crashLive), snapJournal);

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult res = recovery.Recover("slot-i2", crashLive, ValidateDocument);
            Assert.That(res.Success, Is.False, "Default FinalizePublishedLive must verify rollback before advancing to Cleaned.");
            Assert.That(res.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            Assert.That(res.IsReadOnly, Is.True);
            Assert.That(new SlotTransactionJournalStore(crashLive, _storage).Read().State, Is.EqualTo(SlotTransactionState.Publishing));
        }

        [Test]
        public void Recovery_I3_TransientValidationErrorAfterRetryPublish_DefersInsteadOfLockingReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-i3-retry.sav");
            WriteDocument(livePath, "v1", null);
            string baseSha = _storage.ComputeSha256(livePath);
            string txId = "i3retry01";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candPath, "v2", null);
            string candSha = _storage.ComputeSha256(candPath);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            var j = new SlotTransactionJournal
            {
                SlotId = "slot-i3-r", TransactionId = txId, SlotTransactionSequence = 1, State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha, TargetSaveSchemaVersion = 1, LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candPath), RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(livePath, txId))
            };
            store.Write(j);
            j.CandidateSha256 = candSha; j.State = SlotTransactionState.CandidateWritten; store.Write(j);
            j.State = SlotTransactionState.CandidateValidated; store.Write(j);
            j.RollbackSha256 = baseSha; j.State = SlotTransactionState.Publishing; store.Write(j);

            int liveValidateCalls = 0;
            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate, new SlotRecoveryOptions { DeferOnTransientIo = true });
            SlotTransactionRecoveryResult res = recovery.Recover("slot-i3-r", livePath, path =>
            {
                if (SlotTransactionPaths.PathComparer.Equals(path, livePath) && ++liveValidateCalls == 2)
                    throw new IOException("Transient AV scan lock after publish");
                return ValidateDocument(path);
            });

            Assert.That(res.Success, Is.False);
            Assert.That(res.IsTransient, Is.True);
            Assert.That(res.IsReadOnly, Is.False);
            Assert.That(gate.IsWriteAllowed("slot-i3-r"), Is.True);
        }

        [Test]
        public void Coordinator_I7I8M1_ProfileUnexpectedArtifactCleanupFailureAfterCommittedAndCancelDuringPublish()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-profile.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            var profile = new TestProfile(livePath, _storage);

            // I8: CleanupArtifacts throws after durable Committed write -> AfterCommitted still fires once & protection clears!
            gate.Protect("slot-prof", SlotWriteBlockReason.ReadOnlyIntegrityFailure, "authorized recovery");
            int afterCommittedCount = 0;
            profile.ThrowOnCleanup = true;
            SlotTransactionResult res = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-prof",
                LivePath = livePath,
                AllowProtectedSlotWrite = true,
                Profile = profile,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument,
                AfterCommitted = () => afterCommittedCount++
            });
            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(afterCommittedCount, Is.EqualTo(1), "AfterCommitted must still execute once when CleanupArtifacts throws after durable commit.");
            Assert.That(gate.IsWriteAllowed("slot-prof"), Is.True, "Authorized protection must clear on durable commit.");

            // Advance to Cleaned via a normal commit, then test I7: Profile Commit rejects unexpected artifact before Prepared!
            profile.ThrowOnCleanup = false;
            var recoveryForClean = new SlotTransactionRecovery(_storage, gate, new SlotRecoveryOptions { Profile = profile });
            Assert.That(recoveryForClean.Recover("slot-prof", livePath, ValidateDocument).Success, Is.True);
            Assert.That(profile.Read().State, Is.EqualTo(SlotTransactionState.Cleaned));

            profile.ForceUnexpectedArtifacts = true;
            string prevTxId = profile.Read().TransactionId;
            SlotTransactionResult rejected = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-prof",
                LivePath = livePath,
                Profile = profile,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            });
            Assert.That(rejected.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(profile.Read().TransactionId, Is.EqualTo(prevTxId), "Previous journal must not be overwritten.");

            // M1: Cancellation occurring inside TryExecutePublishTransition returns Deferred (never ReadOnly).
            string cancelLive = Path.Combine(_temporaryRoot, "slot-cancel.sav");
            using var cts = new System.Threading.CancellationTokenSource();
            var cancelGate = new CancelDuringPublishGate(new SlotWriteProtectionGate(), cts);
            var cancelCoord = new SlotTransactionCoordinator(_storage, cancelGate);
            SlotTransactionResult cancelled = cancelCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-cancel",
                LivePath = cancelLive,
                CancellationToken = cts.Token,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            });
            Assert.That(cancelled.Status, Is.EqualTo(SlotTransactionStatus.Deferred));
            Assert.That(cancelGate.IsWriteAllowed("slot-cancel"), Is.True);

            // I11: OperationCanceledException thrown AFTER durable Committed (in Profile.CleanupArtifacts) still runs AfterCommitted & returns Committed!
            string postCancelLive = Path.Combine(_temporaryRoot, "slot-i11-postcancel.sav");
            var i11Gate = new SlotWriteProtectionGate();
            i11Gate.Protect("slot-i11", SlotWriteBlockReason.ReadOnlyIntegrityFailure, "authorized");
            var i11Profile = new TestProfile(postCancelLive, _storage) { ThrowCancelOnCleanup = true };
            int i11AfterCount = 0;
            SlotTransactionResult i11Res = new SlotTransactionCoordinator(_storage, i11Gate).Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i11",
                LivePath = postCancelLive,
                AllowProtectedSlotWrite = true,
                Profile = i11Profile,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument,
                AfterCommitted = () => i11AfterCount++
            });
            Assert.That(i11Res.Status, Is.EqualTo(SlotTransactionStatus.Committed));
            Assert.That(i11AfterCount, Is.EqualTo(1));
            Assert.That(i11Gate.IsWriteAllowed("slot-i11"), Is.True);

            // I11: OperationCanceledException thrown in BeforeCommit (after replaceAttempted) must NOT mark Publishing -> Aborted!
            string beforeCommitCancelLive = Path.Combine(_temporaryRoot, "slot-i11-bc.sav");
            var bcCoord = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(bcCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i11-bc",
                LivePath = beforeCommitCancelLive,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);
            SlotTransactionResult bcRes = bcCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-i11-bc",
                LivePath = beforeCommitCancelLive,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument,
                BeforeCommit = _ => throw new OperationCanceledException("Cancelled after live replacement")
            });
            Assert.That(bcRes.Success, Is.False);
            Assert.That(new SlotTransactionJournalStore(beforeCommitCancelLive, _storage).Read().State, Is.EqualTo(SlotTransactionState.RolledBack));
            Assert.That(ReadDocument(beforeCommitCancelLive).Payload, Is.EqualTo("v1"));
        }

        private sealed class CancelDuringPublishGate : ISlotVersionedWriteProtection
        {
            private readonly SlotWriteProtectionGate _inner;
            private readonly System.Threading.CancellationTokenSource _cts;
            public CancelDuringPublishGate(SlotWriteProtectionGate inner, System.Threading.CancellationTokenSource cts) { _inner = inner; _cts = cts; }
            public void Protect(string slotId, SlotWriteBlockReason reason, string details) => _inner.Protect(slotId, reason, details);
            public bool IsWriteAllowed(string slotId) => _inner.IsWriteAllowed(slotId);
            public bool TryGetProtection(string slotId, out SlotWriteProtection protection) => _inner.TryGetProtection(slotId, out protection);
            public void Clear(string slotId) => _inner.Clear(slotId);
            public bool TryGetProtectionWithVersion(string slotId, out SlotWriteProtection protection, out long version) => _inner.TryGetProtectionWithVersion(slotId, out protection, out version);
            public bool ClearIfVersionMatches(string slotId, long expectedVersion) => _inner.ClearIfVersionMatches(slotId, expectedVersion);
            public void SynchronizeCancellationWithPublish(string slotId) => _inner.SynchronizeCancellationWithPublish(slotId);
            public bool TryExecutePublishTransition(string slotId, Func<bool, SlotWriteProtection, long, bool> authorizeUnderLock, Action enterPublishing)
            {
                _cts.Cancel();
                return _inner.TryExecutePublishTransition(slotId, authorizeUnderLock, enterPublishing);
            }
        }

        private sealed class TestProfile : SlotTransactionProfile
        {
            private readonly SlotTransactionJournalStore _inner;
            public bool ThrowOnCleanup;
            public bool ThrowCancelOnCleanup;
            public bool ForceUnexpectedArtifacts;
            public TestProfile(string livePath, ISlotTransactionStorage storage) => _inner = new SlotTransactionJournalStore(livePath, storage);
            public override string JournalPath => _inner.JournalPath;
            public override SlotTransactionJournal Read() => _inner.Read();
            public override void Write(SlotTransactionJournal journal) => _inner.Write(journal);
            public override void CleanupOrphanedTemps(SlotTransactionJournal j) => _inner.CleanupOrphanedTemps(j);
            public override bool HasUnexpectedArtifacts(IReadOnlyList<string> artifacts, string cand, string rb) => ForceUnexpectedArtifacts;
            public override SlotTransactionResult PlanArtifacts(string txId, string baseSha, string rbPath, bool bounded, out string expectedRotated)
            { expectedRotated = null; return null; }
            public override bool CleanupArtifacts(SlotTransactionJournal journal, string cand, string rb)
            {
                if (ThrowCancelOnCleanup) throw new OperationCanceledException("Simulated post-commit cancel");
                if (ThrowOnCleanup) throw new InvalidOperationException("Simulated cleanup throw");
                return true;
            }
            public override void ArchiveCompletedEvidence(IReadOnlyList<string> artifacts, string liveSha) { }
        }

        private static void WriteDocument(string path, string payload, SlotTransactionMarker marker)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var doc = new SampleSlotDocument
            {
                Version = 1,
                Payload = payload,
                Marker = marker
            };
            File.WriteAllText(path, JsonUtility.ToJson(doc), new UTF8Encoding(false));
        }

        private static bool ValidateDocument(string path)
        {
            SampleSlotDocument doc = ReadDocument(path);
            return doc != null && doc.Version > 0 && !string.IsNullOrEmpty(doc.Payload);
        }

        private static SlotTransactionMarker ReadDocumentMarker(string path) => ReadDocument(path)?.Marker;

        private static SampleSlotDocument ReadDocument(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                return JsonUtility.FromJson<SampleSlotDocument>(json);
            }
            catch
            {
                return null;
            }
        }

        [Test]
        public void SlotTransactionPaths_PosixBoundedHelpers_ReturnExpectedTokensAndPaths()
        {
            string livePath = Path.Combine(_temporaryRoot, "Slot_1.es3");
            Assert.That(SlotTransactionPaths.PosixRollbackSlotToken(2), Is.EqualTo("slot0"));
            Assert.That(SlotTransactionPaths.PosixRollbackSlotToken(3), Is.EqualTo("slot1"));
            Assert.That(SlotTransactionPaths.IsBoundedPosixRollbackPath(SlotTransactionPaths.Rollback(livePath, "slot0")), Is.True);
            Assert.That(SlotTransactionPaths.IsBoundedPosixRollbackPath(SlotTransactionPaths.Rollback(livePath, "slot1")), Is.True);
            Assert.That(SlotTransactionPaths.IsBoundedPosixRollbackPath(SlotTransactionPaths.Rollback(livePath, "tx-1")), Is.False);
            Assert.That(SlotTransactionPaths.PosixRetiredCandidate(livePath), Is.EqualTo(livePath + ".retired-candidate.tmp"));
        }

        [Test]
        public void Coordinator_PosixBoundedRollback_AlternatesTwoSlotsAndRejectsTamperedPriorRollback()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-posix-bounded.sav");
            var posixStorage = new FileSlotTransactionStorage(null, null, forcePosixPolicyForTests: true);
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(posixStorage, gate);
            var recovery = new SlotTransactionRecovery(posixStorage, gate);

            SlotTransactionResult ExecuteSave(string payload) => coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-posix-bounded",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                WriteCandidate = (path, marker) => WriteDocument(path, payload, marker),
                ValidateSlot = ValidateDocument
            });

            SlotTransactionResult tx1 = ExecuteSave("v1");
            Assert.That(tx1.Success, Is.True, tx1.Error);
            Assert.That(tx1.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));

            SlotTransactionResult tx2 = ExecuteSave("v2");
            Assert.That(tx2.Success, Is.True, tx2.Error);
            Assert.That(tx2.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            string slot0 = SlotTransactionPaths.Rollback(livePath, "slot0");
            Assert.That(File.Exists(slot0), Is.True);
            Assert.That(posixStorage.ComputeSha256(slot0), Is.EqualTo(tx1.Journal.CandidateSha256));

            SlotTransactionResult tx3 = ExecuteSave("v3");
            Assert.That(tx3.Success, Is.True, tx3.Error);
            Assert.That(tx3.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            string slot1 = SlotTransactionPaths.Rollback(livePath, "slot1");
            Assert.That(File.Exists(slot1), Is.True);
            Assert.That(posixStorage.ComputeSha256(slot1), Is.EqualTo(tx2.Journal.CandidateSha256));
            Assert.That(tx3.Journal.RetainedRollbackFileName, Is.EqualTo(Path.GetFileName(slot0)));
            Assert.That(tx3.Journal.RetainedRollbackSha256, Is.EqualTo(tx1.Journal.CandidateSha256));

            // Seq 4 rotates slot0 using trusted carried RetainedRollbackSha256 (tx1), NOT self-hashing.
            SlotTransactionResult tx4 = ExecuteSave("v4");
            Assert.That(tx4.Success, Is.True, tx4.Error);
            Assert.That(tx4.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(tx4.Journal.ExpectedRotatedRollbackSha256, Is.EqualTo(tx1.Journal.CandidateSha256));
            Assert.That(posixStorage.ComputeSha256(slot0), Is.EqualTo(tx3.Journal.CandidateSha256));
            Assert.That(tx4.Journal.RetainedRollbackFileName, Is.EqualTo(Path.GetFileName(slot1)));
            Assert.That(tx4.Journal.RetainedRollbackSha256, Is.EqualTo(tx2.Journal.CandidateSha256));

            // Startup recovery must accept the bounded 2-slot state without false unjournaled-artifact alarms.
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-posix-bounded", livePath, ValidateDocument);
            Assert.That(rec.Success, Is.True, rec.Error);
            Assert.That(rec.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));

            // Tampering retained slot1 must cause seq 5 to protect ReadOnly and preserve tampered file untouched.
            File.WriteAllText(slot1, "tampered-rollback-slot1");
            SlotTransactionResult tx5 = ExecuteSave("v5");
            Assert.That(tx5.Success, Is.False);
            Assert.That(tx5.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.ReadAllText(slot1), Is.EqualTo("tampered-rollback-slot1"));
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v4"));
        }

        [Test]
        public void Recovery_CleanedWithUnexpectedArtifact_ProtectsReadOnlyBeforeFinalizePublishedLive()
        {
            string baseHash = new string('a', 64);
            string candHash = new string('b', 64);
            SlotRecoveryDecision decision = SlotTransactionRecoveryResolver.Resolve(new SlotRecoveryEvidence
            {
                Journal = new SlotTransactionJournal
                {
                    JournalSchemaVersion = 1,
                    SlotId = "slot-clean-unexpected",
                    TransactionId = "tx-clean",
                    SlotTransactionSequence = 2,
                    State = SlotTransactionState.Cleaned,
                    BaseLiveSha256 = baseHash,
                    CandidateSha256 = candHash,
                    RollbackSha256 = baseHash,
                    TargetSaveSchemaVersion = 1
                },
                HasUnjournaledArtifacts = true,
                LiveSha256 = candHash,
                LiveValid = true
            });

            Assert.That(decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
        }

        [Test]
        public void Coordinator_CommittedWithUnexpectedForeignArtifact_StaysCommittedInsteadOfFalselyMarkingCleaned()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-foreign-artifact.sav");
            string foreignArtifact = livePath + SlotTransactionPaths.TransactionArtifactInfix + "foreign.rollback";
            var coordinator = new SlotTransactionCoordinator(_storage);

            SlotTransactionResult result = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-foreign-artifact",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "v1", marker),
                ValidateSlot = ValidateDocument,
                BeforeCommit = _ => File.WriteAllText(foreignArtifact, "foreign-unowned-artifact")
            });

            Assert.That(result.Success, Is.True, result.Error);
            Assert.That(result.Status, Is.EqualTo(SlotTransactionStatus.Committed));
            Assert.That(result.Journal.State, Is.EqualTo(SlotTransactionState.Committed));
            Assert.That(File.Exists(foreignArtifact), Is.True, "Unowned foreign artifact must never be blind-deleted.");
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void Restore_LiveReplacedDuringStaging_RefusesNewTarget(bool absent, bool posix)
        {
            var storage = new FileSlotTransactionStorage(true, true, posix);
            string live = Path.Combine(_temporaryRoot, "live.sav");
            string rollback = live + ".rollback";
            File.WriteAllText(rollback, "rollback");
            if (!absent) File.WriteAllText(live, "faulty");
            string observed = storage.ComputeSha256(live);
            string baseSha = storage.ComputeSha256(rollback);
            bool injected = false;
            bool restored = storage.RestoreVerifiedRollback(rollback, live, baseSha, observed, absent, path =>
            {
                var persisted = storage.PersistFile(path);
                if (!injected)
                {
                    injected = true;
                    File.WriteAllText(live, "newer");
                }
                return persisted;
            });
            Assert.That(injected, Is.True);
            Assert.That(restored, Is.False);
            Assert.That(File.ReadAllText(live), Is.EqualTo("newer"));
            Assert.That(File.ReadAllText(rollback), Is.EqualTo("rollback"));
            Assert.That(Directory.GetFiles(_temporaryRoot, "*.restore.*"), Is.Empty);
        }

        [Test]
        public void Restore_MissingExpectationNeverAdoptsExistingLive()
        {
            string live = Path.Combine(_temporaryRoot, "newer.sav");
            string rollback = live + ".rollback";
            File.WriteAllText(rollback, "rollback");
            string baseSha = _storage.ComputeSha256(rollback);
            string missing = _storage.ComputeSha256(live);
            File.WriteAllText(live, "created later");
            Assert.That(_storage.RestoreVerifiedRollback(rollback, live, baseSha, missing, true), Is.False);
            Assert.That(_storage.RestoreVerifiedRollback(rollback, live, baseSha, null, true), Is.False);
            Assert.That(File.ReadAllText(live), Is.EqualTo("created later"));
        }

        [Test]
        public void Storage_RestoreVerifiedRollback_RefusesOverwritingThirdPartyNewerLive()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-guard-live.sav");
            string rollbackPath = Path.Combine(_temporaryRoot, "slot-guard-live.sav.txn.rb.rollback");
            WriteDocument(rollbackPath, "old-base", null);
            string baseSha = _storage.ComputeSha256(rollbackPath);

            WriteDocument(livePath, "expected-failed-candidate", null);
            string expectedFailedSha = _storage.ComputeSha256(livePath);

            // External writer updates live before restore runs.
            WriteDocument(livePath, "third-party-newer-live", null);
            byte[] newerBytes = File.ReadAllBytes(livePath);

            bool restored = _storage.RestoreVerifiedRollback(
                rollbackPath,
                livePath,
                expectedRollbackSha256: baseSha,
                expectedLiveSha256: expectedFailedSha,
                allowMissingLive: false);

            Assert.That(restored, Is.False);
            CollectionAssert.AreEqual(newerBytes, File.ReadAllBytes(livePath));
        }

        [Test]
        public void Recovery_AbortCandidateKeepLive_RetiresVerifiedCandidateOnPosixPolicy()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-posix-abort.sav");
            string slotId = "slot-posix-abort";
            var posixStorage = new FileSlotTransactionStorage(null, null, forcePosixPolicyForTests: true);
            WriteDocument(livePath, "base-v1", null);
            string baseSha = posixStorage.ComputeSha256(livePath);

            string txId = "tx-posix-abort";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candPath, "cand-v2", null);
            string candSha = posixStorage.ComputeSha256(candPath);

            var store = new SlotTransactionJournalStore(livePath, posixStorage);
            var journal = new SlotTransactionJournal
            {
                SlotId = slotId,
                TransactionId = txId,
                SlotTransactionSequence = 1,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 1,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candPath),
                RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(livePath, "slot1"))
            };
            store.Write(journal);
            journal.CandidateSha256 = candSha;
            journal.State = SlotTransactionState.CandidateWritten;
            journal.LastDurableStep = "CandidateWritten";
            store.Write(journal);

            var recovery = new SlotTransactionRecovery(posixStorage);
            SlotTransactionRecoveryResult res = recovery.Recover(slotId, livePath, ValidateDocument);
            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(res.Decision.Action, Is.EqualTo(SlotRecoveryAction.AbortCandidateKeepLive));
            Assert.That(File.Exists(candPath), Is.False, "Verified candidate should be atomically retired.");
            Assert.That(File.Exists(SlotTransactionPaths.PosixRetiredCandidate(livePath)), Is.True);
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("base-v1"));
        }

        [Test]
        public void LegacyV1JournalWithoutSlotId_RecoversThenContinuesSavingAndRecovering()
        {
            string livePath = Path.Combine(_temporaryRoot, "Slot_1.es3");
            WriteDocument(livePath, "v1-legacy-live", new SlotTransactionMarker
            {
                SlotIndex = 1,
                TransactionId = "legacy-tx-continue",
                SlotTransactionSequence = 4,
                SaveSchemaVersion = 3
            });
            string liveSha = _storage.ComputeSha256(livePath);

            string rawV1Journal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotIndex\": 1,\n" +
                "  \"TransactionId\": \"legacy-tx-continue\",\n" +
                "  \"SlotTransactionSequence\": 4,\n" +
                "  \"State\": 4,\n" +
                "  \"BaseLiveSha256\": \"<missing>\",\n" +
                $"  \"CandidateSha256\": \"{liveSha}\",\n" +
                "  \"RollbackSha256\": \"<missing>\",\n" +
                "  \"TargetSaveSchemaVersion\": 3,\n" +
                "  \"LastDurableStep\": \"Publishing\",\n" +
                "  \"CandidateFileName\": \"Slot_1.es3.txn.legacy-tx-continue.candidate\",\n" +
                "  \"RollbackFileName\": \"Slot_1.es3.txn.legacy-tx-continue.rollback\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawV1Journal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            var coordinator = new SlotTransactionCoordinator(_storage, gate);

            // Step 1: Startup recovery finalizes legacy v1 journal without SlotId.
            SlotTransactionRecoveryResult rec1 = recovery.Recover("1", livePath, ValidateDocument);
            Assert.That(rec1.Success, Is.True, rec1.Error);
            Assert.That(new SlotTransactionJournalStore(livePath, _storage).Read().State, Is.EqualTo(SlotTransactionState.Cleaned));

            // Step 2: Subsequent save with SlotId="1" and LegacySlotIndex=1 MUST succeed (upgrading identity cleanly).
            SlotTransactionResult save = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "1",
                LegacySlotIndex = 1,
                LivePath = livePath,
                TargetSaveSchemaVersion = 4,
                WriteCandidate = (path, marker) => WriteDocument(path, "v2-upgraded", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(save.Success, Is.True, save.Error);
            Assert.That(save.Journal.SlotId, Is.EqualTo("1"));
            Assert.That(save.Journal.SlotIndex, Is.EqualTo(1));
            Assert.That(save.Journal.SlotTransactionSequence, Is.EqualTo(5L));
            Assert.That(save.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v2-upgraded"));

            // Step 3: Next startup recovery succeeds cleanly.
            SlotTransactionRecoveryResult rec2 = recovery.Recover("1", livePath, ValidateDocument);
            Assert.That(rec2.Success, Is.True, rec2.Error);
        }

        [Test]
        public void Recovery_PosixTwoSlot_ReplaysCleanlyWhenBackupRotatedBeforeCrash()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-posix-mid-replay.sav");
            var posixStorage = new FileSlotTransactionStorage(null, null, forcePosixPolicyForTests: true);
            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(posixStorage, gate);

            // Simulate crash AFTER rollback slot0 was already created with base-v1 (ExpectedRotatedRollbackSha256 == <missing>),
            // BEFORE candidate was published to live (live is still base-v1).
            WriteDocument(livePath, "base-v1", null);
            string baseSha = posixStorage.ComputeSha256(livePath);

            const string txId = "tx-posix-mid-crash";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            string slot0Path = SlotTransactionPaths.Rollback(livePath, SlotTransactionPaths.PosixRollbackSlotToken(2));
            WriteDocument(candPath, "candidate-v2", new SlotTransactionMarker
            {
                SlotId = "slot-posix-mid",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                BaseLiveSha256 = baseSha,
                SaveSchemaVersion = 2
            });
            string candSha = posixStorage.ComputeSha256(candPath);

            // Pre-populate slot0 with exact base-v1 bytes (simulating backup rotation succeeded before crash!).
            File.Copy(livePath, slot0Path, overwrite: false);

            var store = new SlotTransactionJournalStore(livePath, posixStorage);
            var journal = new SlotTransactionJournal
            {
                SlotId = "slot-posix-mid",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 2,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candPath),
                RollbackFileName = Path.GetFileName(slot0Path),
                ExpectedRotatedRollbackSha256 = SlotTransactionPaths.MissingDigest
            };
            store.Write(journal);
            journal.CandidateSha256 = candSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);
            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);
            journal.RollbackSha256 = baseSha;
            journal.State = SlotTransactionState.Publishing;
            journal.LastDurableStep = "Publishing";
            store.Write(journal);

            SlotTransactionRecoveryResult res = recovery.Recover("slot-posix-mid", livePath, ValidateDocument);
            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(res.Decision.Action, Is.EqualTo(SlotRecoveryAction.RetryCandidatePublish));
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("candidate-v2"));
            Assert.That(posixStorage.ComputeSha256(slot0Path), Is.EqualTo(baseSha));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.Cleaned));
        }

        [Test]
        public void Recovery_CommittedWithSupersededPriorRollback_CleansSupersededAndReachesCleaned()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-committed-superseded.sav");
            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);

            WriteDocument(livePath, "v3-live", null);
            string liveSha = _storage.ComputeSha256(livePath);

            string currentRbPath = SlotTransactionPaths.Rollback(livePath, "tx-3");
            WriteDocument(currentRbPath, "v2-base", null);
            string v2Sha = _storage.ComputeSha256(currentRbPath);

            string oldRbPath = SlotTransactionPaths.Rollback(livePath, "tx-2");
            WriteDocument(oldRbPath, "v1-old", null);
            string v1Sha = _storage.ComputeSha256(oldRbPath);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            var journal = new SlotTransactionJournal
            {
                SlotId = "slot-sup",
                TransactionId = "tx-3",
                SlotTransactionSequence = 3,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = v2Sha,
                TargetSaveSchemaVersion = 2,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(SlotTransactionPaths.Candidate(livePath, "tx-3")),
                RollbackFileName = Path.GetFileName(currentRbPath),
                SupersededRollbackFileName = Path.GetFileName(oldRbPath),
                SupersededRollbackSha256 = v1Sha
            };
            store.Write(journal);
            journal.CandidateSha256 = liveSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);
            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);
            journal.RollbackSha256 = v2Sha;
            journal.State = SlotTransactionState.Publishing;
            store.Write(journal);
            journal.State = SlotTransactionState.Committed;
            journal.LastDurableStep = "Committed";
            store.Write(journal);

            SlotTransactionRecoveryResult res = recovery.Recover("slot-sup", livePath, ValidateDocument);
            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(res.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            Assert.That(File.Exists(oldRbPath), Is.False, "Superseded prior rollback must be cleaned during Committed finalization.");
            Assert.That(File.Exists(currentRbPath), Is.True);
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.Cleaned));
        }

        [Test]
        public void Coordinator_RejectsUnexpectedArtifactEvenWhenPreviousJournalIsCleaned()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-cleaned-stray.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);

            SlotTransactionResult tx1 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-stray",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "v1", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx1.Success, Is.True, tx1.Error);
            Assert.That(tx1.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));

            // Inject an unjournaled stray transaction artifact next to live.
            string stray = SlotTransactionPaths.Candidate(livePath, "stray-unknown");
            File.WriteAllText(stray, "unexpected-stray");

            SlotTransactionResult tx2 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-stray",
                LivePath = livePath,
                WriteCandidate = (path, marker) => WriteDocument(path, "v2", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx2.Success, Is.False);
            Assert.That(tx2.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(stray), Is.True);
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v1"));
        }

        [Test]
        public void Coordinator_PosixUpgradeFromLegacyGuidRollback_RetiresLegacyGuidRollbackCleanly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-posix-legacy-rb.sav");
            var posixStorage = new FileSlotTransactionStorage(null, null, forcePosixPolicyForTests: true);
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(posixStorage, gate);
            var recovery = new SlotTransactionRecovery(posixStorage, gate);

            // Seed a Cleaned journal with a legacy GUID-named rollback file.
            WriteDocument(livePath, "v2-live", null);
            string v2Sha = posixStorage.ComputeSha256(livePath);
            string legacyGuidRb = SlotTransactionPaths.Rollback(livePath, "legacy-guid-tx2");
            WriteDocument(legacyGuidRb, "v1-old", null);
            string v1Sha = posixStorage.ComputeSha256(legacyGuidRb);

            var store = new SlotTransactionJournalStore(livePath, posixStorage);
            var prev = new SlotTransactionJournal
            {
                SlotId = "slot-posix-upg",
                TransactionId = "legacy-guid-tx2",
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = v1Sha,
                TargetSaveSchemaVersion = 2,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(SlotTransactionPaths.Candidate(livePath, "legacy-guid-tx2")),
                RollbackFileName = Path.GetFileName(legacyGuidRb)
            };
            store.Write(prev);
            prev.CandidateSha256 = v2Sha;
            prev.State = SlotTransactionState.CandidateWritten;
            store.Write(prev);
            prev.State = SlotTransactionState.CandidateValidated;
            store.Write(prev);
            prev.RollbackSha256 = v1Sha;
            prev.State = SlotTransactionState.Publishing;
            store.Write(prev);
            prev.State = SlotTransactionState.Committed;
            store.Write(prev);
            prev.State = SlotTransactionState.Cleaned;
            prev.LastDurableStep = "Cleaned";
            store.Write(prev);

            // Next save under POSIX bounded 2-slot mode must record and retire legacy GUID rollback cleanly.
            SlotTransactionResult tx3 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-posix-upg",
                LivePath = livePath,
                TargetSaveSchemaVersion = 2,
                WriteCandidate = (path, marker) => WriteDocument(path, "v3-upgraded", marker),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx3.Success, Is.True, tx3.Error);
            Assert.That(tx3.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(File.Exists(legacyGuidRb), Is.False, "Legacy GUID rollback should be atomically retired.");
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v3-upgraded"));

            SlotTransactionRecoveryResult rec = recovery.Recover("slot-posix-upg", livePath, ValidateDocument);
            Assert.That(rec.Success, Is.True, rec.Error);
        }

        [Test]
        public void Recovery_PosixExchangeResidue_SwappedBaseAtCandidatePath_RetiresCleanly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-exchange-residue.sav");
            var posixStorage = new FileSlotTransactionStorage(null, null, forcePosixPolicyForTests: true);
            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(posixStorage, gate);

            // Simulate crash AFTER RENAME_EXCHANGE succeeded and BEFORE unlink(candidatePath):
            // live == candidate-v2, rollback == base-v1, candidatePath == swapped-out base-v1, journal == Publishing.
            WriteDocument(livePath, "candidate-v2", null);
            string candSha = posixStorage.ComputeSha256(livePath);

            const string txId = "tx-exch-residue";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            string rbPath = SlotTransactionPaths.Rollback(livePath, SlotTransactionPaths.PosixRollbackSlotToken(2));
            WriteDocument(rbPath, "base-v1", null);
            string baseSha = posixStorage.ComputeSha256(rbPath);
            File.Copy(rbPath, candPath, overwrite: false); // Swapped-out base resides at candidatePath.

            var store = new SlotTransactionJournalStore(livePath, posixStorage);
            var journal = new SlotTransactionJournal
            {
                SlotId = "slot-exch",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 2,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candPath),
                RollbackFileName = Path.GetFileName(rbPath),
                ExpectedRotatedRollbackSha256 = SlotTransactionPaths.MissingDigest
            };
            store.Write(journal);
            journal.CandidateSha256 = candSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);
            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);
            journal.RollbackSha256 = baseSha;
            journal.State = SlotTransactionState.Publishing;
            journal.LastDurableStep = "Publishing";
            store.Write(journal);

            SlotTransactionRecoveryResult res = recovery.Recover("slot-exch", livePath, ValidateDocument);
            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(res.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            Assert.That(File.Exists(candPath), Is.False, "Swapped base residue at candidate path must be retired.");
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("candidate-v2"));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.Cleaned));
        }

        [Test]
        public void Recovery_RollbackIntentRecordedWhileLiveStillCandidate_ContinuesRestoreRollback()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-rb-intent-cand.sav");
            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);

            WriteDocument(livePath, "candidate-v2", null);
            string candSha = _storage.ComputeSha256(livePath);

            const string txId = "tx-rb-intent";
            string rbPath = SlotTransactionPaths.Rollback(livePath, txId);
            WriteDocument(rbPath, "base-v1", null);
            string baseSha = _storage.ComputeSha256(rbPath);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            var journal = new SlotTransactionJournal
            {
                SlotId = "slot-rb-intent",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 2,
                LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(SlotTransactionPaths.Candidate(livePath, txId)),
                RollbackFileName = Path.GetFileName(rbPath)
            };
            store.Write(journal);
            journal.CandidateSha256 = candSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);
            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);
            journal.RollbackSha256 = baseSha;
            journal.State = SlotTransactionState.Publishing;
            store.Write(journal);
            // Crash right after persisting RollbackIntentSha256, BEFORE restoring base-v1 onto live!
            journal.RollbackIntentSha256 = baseSha;
            journal.LastDurableStep = "PublishRollbackIntent";
            store.Write(journal);

            SlotTransactionRecoveryResult res = recovery.Recover("slot-rb-intent", livePath, ValidateDocument);
            Assert.That(res.Success, Is.True, res.Error);
            Assert.That(res.Decision.Action, Is.EqualTo(SlotRecoveryAction.RestoreRollback));
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("base-v1"));
            Assert.That(store.Read().State, Is.EqualTo(SlotTransactionState.RolledBack));
        }

        [Test]
        public void Coordinator_SupersededRollbackInheritedAcrossAbortedTransaction_CleansOnNextCommit()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-abort-inherit.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            var recovery = new SlotTransactionRecovery(_storage, gate);

            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-inherit",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            SlotTransactionResult tx2 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-inherit",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx2.Success, Is.True, tx2.Error);
            string tx2Rollback = SlotTransactionPaths.ResolveSibling(livePath, tx2.Journal.RollbackFileName);
            Assert.That(File.Exists(tx2Rollback), Is.True);

            // Tx3 aborts before publish, while tx2Rollback is recorded in Tx3's SupersededRollbackFileName.
            SlotTransactionResult tx3Aborted = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-inherit",
                LivePath = livePath,
                WriteCandidate = (p, m) => throw new InvalidOperationException("Simulated pre-publish abort"),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx3Aborted.Success, Is.False);
            Assert.That(tx3Aborted.Journal.State, Is.EqualTo(SlotTransactionState.Aborted));
            Assert.That(File.Exists(tx2Rollback), Is.True);

            // Tx4 must inherit tx2Rollback, commit v4, clean tx2Rollback (on handle-bound platform), and reach Cleaned!
            SlotTransactionResult tx4 = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-inherit",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v4", m),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx4.Success, Is.True, tx4.Error);
            Assert.That(tx4.Journal.State, Is.EqualTo(SlotTransactionState.Cleaned));
            if (_storage.Capabilities.SupportsExclusiveHandleBoundDeleteAndRename)
                Assert.That(File.Exists(tx2Rollback), Is.False, "Inherited rollback from before aborted tx must be cleaned.");
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v4"));

            SlotTransactionRecoveryResult rec = recovery.Recover("slot-inherit", livePath, ValidateDocument);
            Assert.That(rec.Success, Is.True, rec.Error);
        }

        [Test]
        public void Recovery_RejectsJournalWithInvalidSupersededFileRole()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-bad-role.sav");
            string unrelatedFile = Path.Combine(_temporaryRoot, "important_other_file.sav");
            WriteDocument(livePath, "v2", null);
            File.WriteAllText(unrelatedFile, "do-not-delete");
            string liveSha = _storage.ComputeSha256(livePath);
            string unrelatedSha = _storage.ComputeSha256(unrelatedFile);

            string rawJournal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-bad-role\",\n" +
                "  \"TransactionId\": \"tx-bad-role\",\n" +
                "  \"SlotTransactionSequence\": 2,\n" +
                "  \"State\": 5,\n" +
                "  \"BaseLiveSha256\": \"<missing>\",\n" +
                $"  \"CandidateSha256\": \"{liveSha}\",\n" +
                "  \"RollbackSha256\": \"<missing>\",\n" +
                "  \"TargetSaveSchemaVersion\": 2,\n" +
                "  \"SupersededRollbackFileName\": \"important_other_file.sav\",\n" +
                $"  \"SupersededRollbackSha256\": \"{unrelatedSha}\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawJournal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            SlotTransactionRecoveryResult res = recovery.Recover("slot-bad-role", livePath, ValidateDocument);

            Assert.That(res.Success, Is.False);
            Assert.That(res.IsReadOnly, Is.True);
            Assert.That(File.Exists(unrelatedFile), Is.True, "Unrelated file must never be touched by invalid journal role.");
        }

        [Test]
        public void AtomicFilePromotion_Rollback_RefusesToDeleteThirdPartyModifiedFinal()
        {
            string finalA = Path.Combine(_temporaryRoot, "promoA.sav");
            string tempA = Path.Combine(_temporaryRoot, "promoA.tmp");
            string bakA = Path.Combine(_temporaryRoot, "promoA.bak");
            string finalB = Path.Combine(_temporaryRoot, "promoB.sav");
            string tempB = Path.Combine(_temporaryRoot, "promoB.tmp");
            string bakB = Path.Combine(_temporaryRoot, "promoB.bak");

            File.WriteAllText(finalA, "old-A");
            File.WriteAllText(tempA, "new-A");
            File.WriteAllText(finalB, "old-B");
            File.WriteAllText(tempB, "new-B");

            var hook = new DelegateAtomicPromotionHook((phase, file) =>
            {
                if (phase == AtomicPromotionPhase.BeforeTempPromotion && file.FinalPath == finalB)
                {
                    // Third-party writer updates finalA AFTER promoA was promoted, BEFORE promoB fails!
                    File.WriteAllText(finalA, "third-party-A-newer");
                    throw new IOException("Simulated second-file failure");
                }
            });

            AtomicPromotionResult result = AtomicFilePromotion.Promote(
                new[]
                {
                    new AtomicPromotionFile(finalA, tempA, bakA),
                    new AtomicPromotionFile(finalB, tempB, bakB)
                },
                hook);

            Assert.That(result.Success, Is.False);
            Assert.That(result.RolledBack, Is.False, "Rollback must report failure instead of deleting third-party file.");
            Assert.That(File.ReadAllText(finalA), Is.EqualTo("third-party-A-newer"));
        }

        [Test]
        public void AtomicFilePromotion_IdentityCaptureFailure_RefusesBeforeMutatingAnyFinal()
        {
            string finalA = Path.Combine(_temporaryRoot, "promoIdFailA.sav");
            string tempA = Path.Combine(_temporaryRoot, "promoIdFailA.tmp");
            string bakA = Path.Combine(_temporaryRoot, "promoIdFailA.bak");
            string finalB = Path.Combine(_temporaryRoot, "promoIdFailB.sav");
            string tempB = Path.Combine(_temporaryRoot, "promoIdFailB.tmp");
            string bakB = Path.Combine(_temporaryRoot, "promoIdFailB.bak");
            File.WriteAllText(finalA, "old-A");
            File.WriteAllText(tempA, "new-A");
            File.WriteAllText(finalB, "old-B");
            File.WriteAllText(tempB, "new-B");

            int mutationHooksInvoked = 0;
            var hook = new DelegateAtomicPromotionHook((phase, _) =>
            {
                if (phase == AtomicPromotionPhase.BeforeBackup ||
                    phase == AtomicPromotionPhase.AfterBackup ||
                    phase == AtomicPromotionPhase.BeforeTempPromotion)
                {
                    mutationHooksInvoked++;
                }
            });

            var debugHookField = typeof(AtomicFilePromotion).GetField(
                "DebugFailTempIdentityCaptureForTests",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.That(debugHookField, Is.Not.Null);
            // Inject identity capture failure on the SECOND file; pre-flight must reject BEFORE touching finalA!
            debugHookField.SetValue(null, (Func<string, bool>)(path =>
                StringComparer.OrdinalIgnoreCase.Equals(path, tempB)));
            try
            {
                AtomicPromotionResult result = AtomicFilePromotion.Promote(
                    new[]
                    {
                        new AtomicPromotionFile(finalA, tempA, bakA),
                        new AtomicPromotionFile(finalB, tempB, bakB)
                    },
                    hook);

                Assert.That(result.Success, Is.False);
                Assert.That(result.RolledBack, Is.True);
                Assert.That(result.Error, Does.Contain("identity"));
                Assert.That(mutationHooksInvoked, Is.EqualTo(0),
                    "Pre-flight identity failure must refuse BEFORE any backup/final mutation begins.");
                Assert.That(File.ReadAllText(finalA), Is.EqualTo("old-A"));
                Assert.That(File.ReadAllText(finalB), Is.EqualTo("old-B"));
                Assert.That(File.Exists(bakA), Is.False);
                Assert.That(File.Exists(bakB), Is.False);
            }
            finally
            {
                debugHookField.SetValue(null, null);
            }
        }

        [Test]
        public void AtomicFilePromotion_Rollback_RefusesToDeleteReplacedFileWithSameContentDifferentIdentity()
        {
            string finalA = Path.Combine(_temporaryRoot, "promoSameShaA.sav");
            string tempA = Path.Combine(_temporaryRoot, "promoSameShaA.tmp");
            string bakA = Path.Combine(_temporaryRoot, "promoSameShaA.bak");
            string finalB = Path.Combine(_temporaryRoot, "promoSameShaB.sav");
            string tempB = Path.Combine(_temporaryRoot, "promoSameShaB.tmp");
            string bakB = Path.Combine(_temporaryRoot, "promoSameShaB.bak");

            File.WriteAllText(finalA, "old-A");
            File.WriteAllText(tempA, "same-content-A");
            File.WriteAllText(finalB, "old-B");
            File.WriteAllText(tempB, "new-B");

            var hook = new DelegateAtomicPromotionHook((phase, file) =>
            {
                if (phase == AtomicPromotionPhase.BeforeTempPromotion && file.FinalPath == finalB)
                {
                    // Replace finalA with a brand-new file (new OS FileId) carrying identical content!
                    string replacement = Path.Combine(_temporaryRoot, "promoSameShaA.thirdparty");
                    File.WriteAllText(replacement, "same-content-A");
                    File.Delete(finalA);
                    File.Move(replacement, finalA);
                    throw new IOException("Simulated second-file failure after third-party replacement");
                }
            });

            AtomicPromotionResult result = AtomicFilePromotion.Promote(
                new[]
                {
                    new AtomicPromotionFile(finalA, tempA, bakA),
                    new AtomicPromotionFile(finalB, tempB, bakB)
                },
                hook);

            Assert.That(result.Success, Is.False);
            Assert.That(result.RolledBack, Is.False, "Rollback must refuse deleting a newly created file with a different OS identity even if SHA matches.");
            Assert.That(File.ReadAllText(finalA), Is.EqualTo("same-content-A"));
        }

        [Test]
        public void Coordinator_AbortedCandidateUnreadableDuringAbort_PreservesPreparedJournal()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-abort-locked.sav");
            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            var store = new SlotTransactionJournalStore(livePath, _storage);

            Assert.That(coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-abort-locked",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            FileStream exclusiveLock = null;
            string lockedCandidatePath = null;
            try
            {
                SlotTransactionResult aborted = coordinator.Execute(new SlotTransactionRequest
                {
                    SlotId = "slot-abort-locked",
                    LivePath = livePath,
                    WriteCandidate = (p, m) =>
                    {
                        lockedCandidatePath = p;
                        // Hold exclusive lock with FileShare.None while aborting so CandidateSha256 cannot be read.
                        exclusiveLock = new FileStream(p, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                        throw new IOException("Simulated pre-publish failure with locked candidate");
                    },
                    ValidateSlot = ValidateDocument
                });

                Assert.That(aborted.Success, Is.False);
                SlotTransactionJournal onDisk = store.Read();
                Assert.That(onDisk, Is.Not.Null);
                if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows))
                {
                    // On Windows, FileShare.None prevents hashing the candidate -> journal stays Prepared (non-terminal).
                    Assert.That(onDisk.State, Is.EqualTo(SlotTransactionState.Prepared));
                    Assert.That(File.Exists(lockedCandidatePath), Is.True);

                    // Next transaction must defer instead of overwriting the journal while candidate is unretirable.
                    SlotTransactionResult nextWhileLocked = coordinator.Execute(new SlotTransactionRequest
                    {
                        SlotId = "slot-abort-locked",
                        LivePath = livePath,
                        WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                        ValidateSlot = ValidateDocument
                    });
                    Assert.That(nextWhileLocked.Success, Is.False);
                    Assert.That(nextWhileLocked.Status, Is.EqualTo(SlotTransactionStatus.Deferred));
                }
            }
            finally
            {
                exclusiveLock?.Dispose();
            }

            // Once the lock releases, startup recovery cleanly aborts & retires the candidate.
            var recovery = new SlotTransactionRecovery(_storage, gate);
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-abort-locked", livePath, ValidateDocument);
            Assert.That(rec.Success, Is.True, rec.Error);
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v1"));
        }

        [Test]
        public void Coordinator_PreExistingAbortedJournalWithoutCandidateDigest_RefusesOverwriteWhenCandidateExists()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-abort-nodigest.sav");
            WriteDocument(livePath, "v1", null);
            string liveSha = _storage.ComputeSha256(livePath);

            const string txId = "tx-abort-nodigest";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candPath, "leftover-cand", null);

            string rawJournal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-abort-nodigest\",\n" +
                $"  \"TransactionId\": \"{txId}\",\n" +
                "  \"SlotTransactionSequence\": 1,\n" +
                "  \"State\": 7,\n" +
                $"  \"BaseLiveSha256\": \"{liveSha}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2,\n" +
                $"  \"CandidateFileName\": \"{Path.GetFileName(candPath)}\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawJournal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            SlotTransactionResult res = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-abort-nodigest",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            });

            Assert.That(res.Success, Is.False);
            Assert.That(res.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(candPath), Is.True, "Unverified candidate must be preserved.");
            var store = new SlotTransactionJournalStore(livePath, _storage);
            Assert.That(store.Read().TransactionId, Is.EqualTo(txId), "Previous journal must NOT be overwritten.");
        }

        [Test]
        public void RecoveryAndCoordinator_RejectCandidateFileNameFromDifferentTransactionId()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-wrong-cand-txid.sav");
            WriteDocument(livePath, "v1", null);
            string liveSha = _storage.ComputeSha256(livePath);

            string foreignCandPath = SlotTransactionPaths.Candidate(livePath, "other-tx-999");
            WriteDocument(foreignCandPath, "foreign-cand", null);

            string rawJournal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-wrong-cand-txid\",\n" +
                "  \"TransactionId\": \"tx-current-001\",\n" +
                "  \"SlotTransactionSequence\": 1,\n" +
                "  \"State\": 1,\n" +
                $"  \"BaseLiveSha256\": \"{liveSha}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2,\n" +
                $"  \"CandidateFileName\": \"{Path.GetFileName(foreignCandPath)}\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawJournal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-wrong-cand-txid", livePath, ValidateDocument);
            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(File.Exists(foreignCandPath), Is.True, "Foreign candidate must not be adopted or deleted.");

            var gate2 = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate2);
            SlotTransactionResult tx = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-wrong-cand-txid",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx.Success, Is.False);
            Assert.That(tx.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
        }

        [Test]
        public void Coordinator_RejectsJournalWithUnpairedSupersededDigest()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-unpaired-superseded.sav");
            WriteDocument(livePath, "v1", null);
            string liveSha = _storage.ComputeSha256(livePath);

            string rawJournal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-unpaired-superseded\",\n" +
                "  \"TransactionId\": \"tx-unpaired-001\",\n" +
                "  \"SlotTransactionSequence\": 1,\n" +
                "  \"State\": 6,\n" +
                "  \"BaseLiveSha256\": \"<missing>\",\n" +
                $"  \"CandidateSha256\": \"{liveSha}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2,\n" +
                $"  \"SupersededRollbackSha256\": \"{liveSha}\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawJournal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var coordinator = new SlotTransactionCoordinator(_storage, gate);
            SlotTransactionResult tx = coordinator.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-unpaired-superseded",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            });

            Assert.That(tx.Success, Is.False);
            Assert.That(tx.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            var store = new SlotTransactionJournalStore(livePath, _storage);
            Assert.That(store.Read().TransactionId, Is.EqualTo("tx-unpaired-001"));
        }

        [Test]
        public void Recovery_TransientFileNotFoundDuringValidation_ProtectsInsteadOfOverwritingLive()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-val-fnf.sav");
            WriteDocument(livePath, "v2-valid", null);
            string liveSha = _storage.ComputeSha256(livePath);

            const string txId = "tx-val-fnf";
            string rbPath = SlotTransactionPaths.Rollback(livePath, txId);
            WriteDocument(rbPath, "v1-rollback", null);
            string rbSha = _storage.ComputeSha256(rbPath);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            var journal = new SlotTransactionJournal
            {
                SlotId = "slot-val-fnf",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = rbSha,
                TargetSaveSchemaVersion = 2,
                CandidateFileName = Path.GetFileName(SlotTransactionPaths.Candidate(livePath, txId)),
                RollbackFileName = Path.GetFileName(rbPath)
            };
            store.Write(journal);
            journal.CandidateSha256 = liveSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);
            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);
            journal.RollbackSha256 = rbSha;
            journal.State = SlotTransactionState.Publishing;
            store.Write(journal);

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            SlotTransactionRecoveryResult res = recovery.Recover(
                "slot-val-fnf",
                livePath,
                path =>
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(path, livePath))
                        throw new FileNotFoundException("Simulated transient invisibility during validation.", path);
                    return ValidateDocument(path);
                });

            Assert.That(res.Success, Is.False);
            Assert.That(res.IsReadOnly, Is.True);
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v2-valid"), "Valid live must NOT be overwritten by rollback on transient FileNotFoundException.");
        }

        [Test]
        public void Recovery_WhitespaceTransactionIdWithCandidate_ProtectsReadOnlyWithoutThrowing()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-ws-txid.sav");
            WriteDocument(livePath, "v1", null);
            string liveSha = _storage.ComputeSha256(livePath);

            string rawJournal =
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-ws-txid\",\n" +
                "  \"TransactionId\": \"   \",\n" +
                "  \"SlotTransactionSequence\": 1,\n" +
                "  \"State\": 1,\n" +
                $"  \"BaseLiveSha256\": \"{liveSha}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2,\n" +
                "  \"CandidateFileName\": \"slot-ws-txid.sav.txn.other.candidate\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawJournal, new UTF8Encoding(false));

            var gate = new SlotWriteProtectionGate();
            var recovery = new SlotTransactionRecovery(_storage, gate);
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-ws-txid", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(SlotTransactionPaths.IsValidCandidateFileName(livePath, "slot-ws-txid.sav.txn.other.candidate", "   "), Is.False);
            Assert.That(SlotTransactionPaths.IsValidTransactionId("   "), Is.False);
            Assert.That(SlotTransactionPaths.IsValidTransactionId("tx/bad"), Is.False);
        }

        [Test]
        public void AtomicFilePromotion_ThirdPartyReplacesTempDuringBeforeTempPromotion_PreservesReplacedTemp()
        {
            string finalA = Path.Combine(_temporaryRoot, "promoRepTempA.sav");
            string tempA = Path.Combine(_temporaryRoot, "promoRepTempA.tmp");
            string bakA = Path.Combine(_temporaryRoot, "promoRepTempA.bak");
            File.WriteAllText(finalA, "old-A");
            File.WriteAllText(tempA, "original-temp-A");

            var hook = new DelegateAtomicPromotionHook((phase, file) =>
            {
                if (phase == AtomicPromotionPhase.BeforeTempPromotion && file.FinalPath == finalA)
                {
                    File.WriteAllText(tempA, "third-party-temp-replacement");
                }
            });

            AtomicPromotionResult result = AtomicFilePromotion.Promote(
                new[] { new AtomicPromotionFile(finalA, tempA, bakA) },
                hook);

            Assert.That(result.Success, Is.False);
            Assert.That(result.RolledBack, Is.True);
            Assert.That(File.ReadAllText(finalA), Is.EqualTo("old-A"));
            Assert.That(File.Exists(tempA), Is.True, "Rollback must NOT delete a third-party-replaced temp file.");
            Assert.That(File.ReadAllText(tempA), Is.EqualTo("third-party-temp-replacement"));
        }

        [Test]
        public void Recovery_PreservesSwappedDistinctJournalTemp_AndProtectsReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-swapped-jtmp.sav");
            var initCoord = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(initCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-swapped-jtmp",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);
            string liveSha = _storage.ComputeSha256(livePath);
            var store = new SlotTransactionJournalStore(livePath, _storage);

            string swappedJournalTemp = store.JournalPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(swappedJournalTemp, "{\"v\":\"third-party-non-journal\"}", new UTF8Encoding(false));

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-swapped-jtmp", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(File.Exists(swappedJournalTemp), Is.True, "Non-empty unowned .tmp.* must be preserved for arbitration.");
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("v2"));
        }

        [Test]
        public void Recovery_PreservesValidDistinctTransactionJournalTemp_AndProtectsReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-distinct-jtmp.sav");
            var initCoord = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(initCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-distinct-jtmp",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);
            string liveSha = _storage.ComputeSha256(livePath);
            var store = new SlotTransactionJournalStore(livePath, _storage);

            string distinctTemp = store.JournalPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(distinctTemp,
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-distinct-jtmp\",\n" +
                "  \"TransactionId\": \"tx-other-actor-001\",\n" +
                "  \"SlotTransactionSequence\": 1,\n" +
                "  \"State\": 6,\n" +
                "  \"BaseLiveSha256\": \"<missing>\",\n" +
                $"  \"CandidateSha256\": \"{liveSha}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2\n" +
                "}",
                new UTF8Encoding(false));

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-distinct-jtmp", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(File.Exists(distinctTemp), Is.True, "Valid journal temp from another TransactionId must be preserved.");
        }

        [Test]
        public void Recovery_PreservesHigherSequenceJournalTemp_AndProtectsReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-highseq-jtmp.sav");
            var initCoord = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            SlotTransactionResult tx1 = initCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-highseq-jtmp",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            });
            Assert.That(tx1.Success, Is.True);
            string liveSha = _storage.ComputeSha256(livePath);
            var store = new SlotTransactionJournalStore(livePath, _storage);

            string higherSeqTemp = store.JournalPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(higherSeqTemp,
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-highseq-jtmp\",\n" +
                $"  \"TransactionId\": \"{tx1.Journal.TransactionId}\",\n" +
                $"  \"SlotTransactionSequence\": {tx1.Journal.SlotTransactionSequence + 1},\n" +
                "  \"State\": 1,\n" +
                $"  \"BaseLiveSha256\": \"{liveSha}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2\n" +
                "}",
                new UTF8Encoding(false));

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-highseq-jtmp", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(File.Exists(higherSeqTemp), Is.True, "Higher-sequence journal temp must be preserved.");
        }

        [Test]
        public void Recovery_PreservesIllegalPredecessorCommittedTempWhenAuthoritativeIsAborted_AndCleansLegalPublishingPredecessor()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-illegal-pred.sav");
            WriteDocument(livePath, "v1", null);
            string baseSha = _storage.ComputeSha256(livePath);

            const string txId = "tx-abort-vs-commit";
            string candName = Path.GetFileName(SlotTransactionPaths.Candidate(livePath, txId));
            string rbName = Path.GetFileName(SlotTransactionPaths.Rollback(livePath, txId));
            string candSha = new string('c', 64);

            // Transition through Prepared -> CandidateWritten -> CandidateValidated -> Publishing -> Aborted
            // so the authoritative Aborted journal holds the EXACT SAME immutable digests as Committed/Publishing!
            var store = new SlotTransactionJournalStore(livePath, _storage);
            var authoritative = new SlotTransactionJournal
            {
                SlotId = "slot-illegal-pred",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 2,
                CandidateFileName = candName,
                RollbackFileName = rbName
            };
            store.Write(authoritative);
            authoritative.CandidateSha256 = candSha;
            authoritative.State = SlotTransactionState.CandidateWritten;
            store.Write(authoritative);
            authoritative.State = SlotTransactionState.CandidateValidated;
            store.Write(authoritative);
            authoritative.RollbackSha256 = baseSha;
            authoritative.State = SlotTransactionState.Publishing;
            store.Write(authoritative);
            authoritative.State = SlotTransactionState.Aborted;
            store.Write(authoritative);

            // 1. Positive control: Publishing (4) -> Aborted (7) IS reachable with identical immutable evidence -> cleaned cleanly!
            string legalPredTemp = store.JournalPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(legalPredTemp,
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-illegal-pred\",\n" +
                $"  \"TransactionId\": \"{txId}\",\n" +
                "  \"SlotTransactionSequence\": 2,\n" +
                "  \"State\": 4,\n" +
                $"  \"BaseLiveSha256\": \"{baseSha}\",\n" +
                $"  \"CandidateSha256\": \"{candSha}\",\n" +
                $"  \"RollbackSha256\": \"{baseSha}\",\n" +
                $"  \"CandidateFileName\": \"{candName}\",\n" +
                $"  \"RollbackFileName\": \"{rbName}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2\n" +
                "}",
                new UTF8Encoding(false));

            var recoveryPos = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult posRes = recoveryPos.Recover("slot-illegal-pred", livePath, ValidateDocument);
            Assert.That(posRes.Success, Is.True, posRes.Error);
            Assert.That(posRes.Decision.Action, Is.EqualTo(SlotRecoveryAction.AcceptLive));
            Assert.That(File.Exists(legalPredTemp), Is.False,
                "Legal predecessor Publishing temp with matching immutable evidence must be cleaned.");

            // 2. Negative case: Committed (5) has lower enum value than Aborted (7) AND identical immutable evidence,
            //    so ONLY state-graph BFS reachability rejects Committed -> Aborted!
            string illegalPredTemp = store.JournalPath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(illegalPredTemp,
                "{\n" +
                "  \"JournalSchemaVersion\": 1,\n" +
                "  \"SlotId\": \"slot-illegal-pred\",\n" +
                $"  \"TransactionId\": \"{txId}\",\n" +
                "  \"SlotTransactionSequence\": 2,\n" +
                "  \"State\": 5,\n" +
                $"  \"BaseLiveSha256\": \"{baseSha}\",\n" +
                $"  \"CandidateSha256\": \"{candSha}\",\n" +
                $"  \"RollbackSha256\": \"{baseSha}\",\n" +
                $"  \"CandidateFileName\": \"{candName}\",\n" +
                $"  \"RollbackFileName\": \"{rbName}\",\n" +
                "  \"TargetSaveSchemaVersion\": 2\n" +
                "}",
                new UTF8Encoding(false));

            var recoveryNeg = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult negRes = recoveryNeg.Recover("slot-illegal-pred", livePath, ValidateDocument);
            Assert.That(negRes.Success, Is.False);
            Assert.That(negRes.IsReadOnly, Is.True);
            Assert.That(File.Exists(illegalPredTemp), Is.True,
                "Committed temp is not a reachable predecessor of Aborted and must NOT be deleted.");

            // 3. Historical temp in CandidateValidated without CandidateSha256 must NOT qualify for deletion.
            var missingCandDigestTemp = authoritative.Copy();
            missingCandDigestTemp.State = SlotTransactionState.CandidateValidated;
            missingCandDigestTemp.CandidateSha256 = null;
            missingCandDigestTemp.RollbackSha256 = null;
            Assert.That(
                SlotTransactionJournalValidator.IsValidSameTransactionHistoryTemp(
                    missingCandDigestTemp,
                    authoritative,
                    isByteIdenticalToAuthoritative: false),
                Is.False,
                "CandidateValidated temp missing CandidateSha256 must never be eligible for historical temp deletion.");
        }

        [Test]
        public void Recovery_PreservesUnrecognizedRollbackStaging_AndProtectsReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-swapped-rbstage.sav");
            var initCoord = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(initCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-swapped-rbstage",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v2", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            // Exact production rollback staging naming: <live>.txn.slot0.rollback.staging.<32hex>
            string swappedRollbackStaging =
                SlotTransactionPaths.Rollback(livePath, SlotTransactionPaths.PosixRollbackSlot0Token) +
                ".staging." +
                Guid.NewGuid().ToString("N");
            Assert.That(SlotTransactionPaths.IsRollbackStaging(livePath, swappedRollbackStaging), Is.True,
                "Test fixture must match exact production IsRollbackStaging pattern.");
            File.WriteAllText(swappedRollbackStaging, "third-party-swapped-rollback-payload");

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-swapped-rbstage", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(File.Exists(swappedRollbackStaging), Is.True,
                "Unrecognized non-empty rollback staging file must survive CleanupOrphanedTemps and trigger ReadOnly arbitration.");
        }

        [Test]
        public void Recovery_LiveExchangeConflictDuringPublishing_ProtectsReadOnlyWithoutRetryingPublish()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-live-conflict.sav");
            WriteDocument(livePath, "base-v1", null);
            string baseSha = _storage.ComputeSha256(livePath);

            const string txId = "tx-pub-conflict";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            WriteDocument(candPath, "candidate-v2", null);
            string candSha = _storage.ComputeSha256(candPath);

            var store = new SlotTransactionJournalStore(livePath, _storage);
            var journal = new SlotTransactionJournal
            {
                SlotId = "slot-live-conflict",
                TransactionId = txId,
                SlotTransactionSequence = 2,
                State = SlotTransactionState.Prepared,
                BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 2,
                CandidateFileName = Path.GetFileName(candPath),
                RollbackFileName = Path.GetFileName(SlotTransactionPaths.Rollback(livePath, txId))
            };
            store.Write(journal);
            journal.CandidateSha256 = candSha;
            journal.State = SlotTransactionState.CandidateWritten;
            store.Write(journal);
            journal.State = SlotTransactionState.CandidateValidated;
            store.Write(journal);
            journal.RollbackSha256 = baseSha;
            journal.State = SlotTransactionState.Publishing;
            store.Write(journal);

            // Live exchange conflict file: <livePath>.exchange-conflict.<guid> (no ".txn." infix!)
            string liveConflict = livePath + ".exchange-conflict." + Guid.NewGuid().ToString("N");
            File.WriteAllText(liveConflict, "preserved-third-party-live");

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-live-conflict", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(rec.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
            Assert.That(File.Exists(liveConflict), Is.True, "Live exchange conflict must be enumerated and preserved.");
            Assert.That(ReadDocument(livePath).Payload, Is.EqualTo("base-v1"),
                "Recovery must NOT retry publish or mutate live while a live exchange conflict exists.");
        }

        [Test]
        public void Recovery_DelegatedJournalExchangeConflict_SurvivesRestartAndProtectsReadOnly()
        {
            string livePath = Path.Combine(_temporaryRoot, "slot-delegated-conflict.sav");
            var initCoord = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(initCoord.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-delegated-conflict",
                LivePath = livePath,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);
            var store = new SlotTransactionJournalStore(livePath, _storage);

            // Simulate a delegated journal publish swapping out a third-party journal and throwing.
            string originalJournalJson = File.ReadAllText(store.JournalPath);
            Assert.Throws<IOException>(() => ZeroEngine.Persistence.Core.AtomicSlotJournalFile.Publish(
                store.JournalPath,
                Encoding.UTF8.GetBytes(originalJournalJson),
                moveFile: (src, dst) => File.Move(src, dst),
                replaceFile: (src, dst, _, _) =>
                {
                    File.WriteAllText(dst, "{\"v\":\"third-party-swapped\"}");
                    string hold = dst + ".hold";
                    File.Move(dst, hold);
                    File.Move(src, dst);
                    File.Move(hold, src);
                    throw new IOException("Simulated delegated exchange throw");
                }));

            string[] conflictsBeforeRecover = Directory.GetFiles(_temporaryRoot, Path.GetFileName(store.JournalPath) + ".exchange-conflict.*");
            Assert.That(conflictsBeforeRecover.Length, Is.EqualTo(1));

            var recovery = new SlotTransactionRecovery(_storage, new SlotWriteProtectionGate());
            SlotTransactionRecoveryResult rec = recovery.Recover("slot-delegated-conflict", livePath, ValidateDocument);

            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(File.Exists(conflictsBeforeRecover[0]), Is.True,
                "Relocated delegated exchange conflict must survive restart recovery cleanup.");
            Assert.That(File.ReadAllText(conflictsBeforeRecover[0]), Is.EqualTo("{\"v\":\"third-party-swapped\"}"));
        }

        [Test]
        public void Coordinator_C3R1_CopyPathCandidateReplacedOrOverwrittenBeforeWriteThrows_ProtectsReadOnlyAndPreservesForeignFile()
        {
            // Case A: Copy path succeeds, external writer replaces candidate with a new file (different identity), WriteCandidate throws IOException.
            string liveA = Path.Combine(_temporaryRoot, "slot-c3r1-copy-replace.sav");
            var coordA = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(coordA.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3r1-a",
                LivePath = liveA,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            string replacedPath = null;
            byte[] foreignBytes = Encoding.UTF8.GetBytes("foreign-replaced-file-identity");
            SlotTransactionResult resA = coordA.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3r1-a",
                LivePath = liveA,
                WriteCandidate = (p, m) =>
                {
                    replacedPath = p;
                    string tempForeign = p + ".ext";
                    File.WriteAllBytes(tempForeign, foreignBytes);
                    File.Delete(p);
                    File.Move(tempForeign, p);
                    throw new IOException("Simulated failure after external candidate replacement");
                },
                ValidateSlot = ValidateDocument
            });
            Assert.That(resA.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(replacedPath), Is.True, "Foreign file replacing copied candidate must NOT be adopted or deleted.");
            CollectionAssert.AreEqual(foreignBytes, File.ReadAllBytes(replacedPath));
            Assert.That(new SlotTransactionJournalStore(liveA, _storage).Read().State, Is.EqualTo(SlotTransactionState.Prepared));

            // Case B: Copy path succeeds, external writer overwrites candidate in-place (same identity, different bytes), WriteCandidate throws IOException.
            string liveB = Path.Combine(_temporaryRoot, "slot-c3r1-copy-inplace.sav");
            var coordB = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(coordB.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3r1-b",
                LivePath = liveB,
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            string overwrittenPath = null;
            byte[] inPlaceForeign = Encoding.UTF8.GetBytes("foreign-inplace-overwrite");
            SlotTransactionResult resB = coordB.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3r1-b",
                LivePath = liveB,
                WriteCandidate = (p, m) =>
                {
                    overwrittenPath = p;
                    using (var fs = new FileStream(p, FileMode.Truncate, FileAccess.Write, FileShare.None))
                        fs.Write(inPlaceForeign, 0, inPlaceForeign.Length);
                    throw new IOException("Simulated failure after external in-place overwrite");
                },
                ValidateSlot = ValidateDocument
            });
            Assert.That(resB.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(overwrittenPath), Is.True, "In-place overwritten candidate must NOT be adopted or deleted.");
            CollectionAssert.AreEqual(inPlaceForeign, File.ReadAllBytes(overwrittenPath));
            Assert.That(new SlotTransactionJournalStore(liveB, _storage).Read().State, Is.EqualTo(SlotTransactionState.Prepared));

            // Case C (I20): Profile path must NOT bypass candidate ownership / in-place overwrite check on abort!
            string liveC = Path.Combine(_temporaryRoot, "slot-c3r1-copy-profile.sav");
            var coordC = new SlotTransactionCoordinator(_storage, new SlotWriteProtectionGate());
            Assert.That(coordC.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3r1-c",
                LivePath = liveC,
                Profile = new TestProfile(liveC, _storage),
                WriteCandidate = (p, m) => WriteDocument(p, "v1", m),
                ValidateSlot = ValidateDocument
            }).Success, Is.True);

            string profileOverwrittenPath = null;
            byte[] profileForeign = Encoding.UTF8.GetBytes("profile-foreign-inplace-overwrite");
            SlotTransactionResult resC = coordC.Execute(new SlotTransactionRequest
            {
                SlotId = "slot-c3r1-c",
                LivePath = liveC,
                Profile = new TestProfile(liveC, _storage),
                WriteCandidate = (p, m) =>
                {
                    profileOverwrittenPath = p;
                    using (var fs = new FileStream(p, FileMode.Truncate, FileAccess.Write, FileShare.None))
                        fs.Write(profileForeign, 0, profileForeign.Length);
                    throw new IOException("Simulated profile failure after external overwrite");
                },
                ValidateSlot = ValidateDocument
            });
            Assert.That(resC.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(profileOverwrittenPath), Is.True, "Profile abort must NOT adopt/delete foreign candidate.");
            CollectionAssert.AreEqual(profileForeign, File.ReadAllBytes(profileOverwrittenPath));
            Assert.That(new SlotTransactionJournalStore(liveC, _storage).Read().State, Is.EqualTo(SlotTransactionState.Prepared));
        }

        [Test]
        public void Recovery_C4_I14_I19_RetryPublishRejectsTamperedCandidate_TransientRollbackDefers_UnspecifiedNeverRollsBack()
        {
            // 1. C4: End-to-end Recovery RetryCandidatePublish must bind expectedCandidateSha256 so a candidate swap
            // occurring AFTER L323 (during rollback verification inside RetryCandidatePublish) is rejected BEFORE live changes!
            string c4Live = Path.Combine(_temporaryRoot, "slot-rec-c4.sav");
            WriteDocument(c4Live, "v1-safe", null);
            string baseSha = _storage.ComputeSha256(c4Live);
            byte[] origV1 = File.ReadAllBytes(c4Live);
            string txId = "recc4tx01";
            string candPath = SlotTransactionPaths.Candidate(c4Live, txId);
            string rbPath = SlotTransactionPaths.Rollback(c4Live, SlotTransactionPaths.PosixRollbackSlotToken(2));
            WriteDocument(candPath, "v2-good", new SlotTransactionMarker { SlotId = "slot-rec-c4", TransactionId = txId, SlotTransactionSequence = 2, BaseLiveSha256 = baseSha, SaveSchemaVersion = 1 });
            File.Copy(c4Live, rbPath, overwrite: false); // pre-rotated rollback so RetryCandidatePublish runs TryVerifyAndPersistFile(rbPath) after L323
            string goodCandSha = _storage.ComputeSha256(candPath);
            WritePublishingCrashJournal(c4Live, "slot-rec-c4", txId, 2, baseSha, goodCandSha, Path.GetFileName(candPath), Path.GetFileName(rbPath));
            byte[] rogueBytes = Encoding.UTF8.GetBytes("rogue-late-candidate-after-l323");
            var lateTamperStorage = new InterceptRollbackVerifyStorage(_storage, rbPath, onVerifyRollback: () =>
            {
                File.WriteAllBytes(candPath, rogueBytes);
                return null; // delegate normal rollback verification so RetryCandidatePublish reaches PublishCandidate!
            });
            var c4Gate = new SlotWriteProtectionGate();
            SlotTransactionRecoveryResult c4Rec = new SlotTransactionRecovery(lateTamperStorage, c4Gate).Recover("slot-rec-c4", c4Live, ValidateDocument);
            Assert.That(c4Rec.Success, Is.False);
            Assert.That(c4Rec.IsReadOnly, Is.True);
            CollectionAssert.AreEqual(origV1, File.ReadAllBytes(c4Live), "Live must remain untouched when candidate is replaced mid-RetryCandidatePublish.");
            CollectionAssert.AreEqual(rogueBytes, File.ReadAllBytes(candPath), "Rogue candidate must be preserved for arbitration.");

            // 2. I14: Transient rollback lock during RetryCandidatePublish must defer (IsTransient=true, IsReadOnly=false) instead of locking ReadOnly.
            string i14Live = Path.Combine(_temporaryRoot, "slot-rec-i14.sav");
            WriteDocument(i14Live, "v1-i14", null);
            string i14BaseSha = _storage.ComputeSha256(i14Live);
            string i14Tx = "reci14tx01";
            string i14Cand = SlotTransactionPaths.Candidate(i14Live, i14Tx);
            string i14Rb = SlotTransactionPaths.Rollback(i14Live, SlotTransactionPaths.PosixRollbackSlotToken(2));
            WriteDocument(i14Cand, "v2-i14", new SlotTransactionMarker { SlotId = "slot-rec-i14", TransactionId = i14Tx, SlotTransactionSequence = 2, BaseLiveSha256 = i14BaseSha, SaveSchemaVersion = 1 });
            File.Copy(i14Live, i14Rb, overwrite: false); // already rotated rollback matching baseSha
            string i14CandSha = _storage.ComputeSha256(i14Cand);
            WritePublishingCrashJournal(i14Live, "slot-rec-i14", i14Tx, 2, i14BaseSha, i14CandSha, Path.GetFileName(i14Cand), Path.GetFileName(i14Rb));
            var transientRbStorage = new InterceptRollbackVerifyStorage(_storage, i14Rb, onVerifyRollback: () =>
                new IOException("Simulated sharing violation on rotated rollback", unchecked((int)0x80070020)));
            var i14Gate = new SlotWriteProtectionGate();
            var i14Recovery = new SlotTransactionRecovery(transientRbStorage, i14Gate, new SlotRecoveryOptions { DeferOnTransientIo = true });
            SlotTransactionRecoveryResult i14Res = i14Recovery.Recover("slot-rec-i14", i14Live, ValidateDocument);
            Assert.That(i14Res.Success, Is.False);
            Assert.That(i14Res.IsTransient, Is.True, "Transient rollback lock in RetryCandidatePublish must defer instead of hitting backup conflict.");
            Assert.That(i14Res.IsReadOnly, Is.False);
            Assert.That(i14Gate.IsWriteAllowed("slot-rec-i14"), Is.True);

            // 3. I19: Custom InspectSlot returning Unspecified ONLY for live (while rollback genuinely returns Valid!)
            // must protect ReadOnly and NEVER trigger RestoreRollback!
            string i19Live = Path.Combine(_temporaryRoot, "slot-rec-i19.sav");
            WriteDocument(i19Live, "v2-live-unverified", null);
            byte[] i19LiveBytes = File.ReadAllBytes(i19Live);
            string i19Tx = "reci19tx01";
            string i19Rb = SlotTransactionPaths.Rollback(i19Live, i19Tx);
            WriteDocument(i19Rb, "v1-rollback", null);
            string i19BaseSha = _storage.ComputeSha256(i19Rb);
            WritePublishingCrashJournal(i19Live, "slot-rec-i19", i19Tx, 2, i19BaseSha, new string('c', 64),
                Path.GetFileName(SlotTransactionPaths.Candidate(i19Live, i19Tx)), Path.GetFileName(i19Rb));
            var i19Gate = new SlotWriteProtectionGate();
            var i19Recovery = new SlotTransactionRecovery(_storage, i19Gate, new SlotRecoveryOptions
            {
                InspectSlot = p => SlotTransactionPaths.PathComparer.Equals(Path.GetFullPath(p), Path.GetFullPath(i19Live))
                    ? default(SlotContentStatus)
                    : (ValidateDocument(p) ? SlotContentStatus.Valid : SlotContentStatus.InvalidCorrupt)
            });
            SlotTransactionRecoveryResult i19Res = i19Recovery.Recover("slot-rec-i19", i19Live, ValidateDocument);
            Assert.That(i19Res.Success, Is.False);
            Assert.That(i19Res.IsReadOnly, Is.True);
            Assert.That(i19Res.Decision.Action, Is.EqualTo(SlotRecoveryAction.ProtectReadOnly));
            CollectionAssert.AreEqual(i19LiveBytes, File.ReadAllBytes(i19Live), "Unspecified live status must NEVER trigger RestoreRollback even when rollback is Valid.");

            // 4. I14 v6+v7: Post-exchange conflict (direct, wrapped in IOException, OR wrapped in InvalidOperationException)
            // after live was swapped must immediately protect ReadOnly (NEVER defer or run TryRestoreBase -> RolledBack)!
            var exchangeWrapModes = new Func<Exception, Exception>[]
            {
                ex => ex,
                ex => new IOException("Wrapped exchange conflict IO", ex),
                ex => new InvalidOperationException("Wrapped exchange conflict Op", ex)
            };
            for (int w = 0; w < exchangeWrapModes.Length; w++)
            {
                string exSlotId = "slot-ex-" + w;
                string exLive = Path.Combine(_temporaryRoot, $"slot-ex-conflict-{w}.sav");
                var exGate = new SlotWriteProtectionGate();
                var exSeedCoord = new SlotTransactionCoordinator(_storage, exGate);
                Assert.That(exSeedCoord.Execute(new SlotTransactionRequest
                {
                    SlotId = exSlotId, LivePath = exLive,
                    WriteCandidate = (p, m) => WriteDocument(p, "v1-base", m), ValidateSlot = ValidateDocument
                }).Success, Is.True);
                byte[] v1BaseBytes = File.ReadAllBytes(exLive);
                var exStorage = new PostExchangeConflictStorage(_storage, exchangeWrapModes[w]);
                var exCoord = new SlotTransactionCoordinator(exStorage, exGate);
                SlotTransactionResult exRes = exCoord.Execute(new SlotTransactionRequest
                {
                    SlotId = exSlotId, LivePath = exLive, DeferOnTransientIo = true,
                    WriteCandidate = (p, m) => WriteDocument(p, "v2-published", m), ValidateSlot = ValidateDocument
                });
                Assert.That(exRes.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly), $"Post-exchange conflict (mode {w}) must immediately protect ReadOnly, never Defer or compensate to RolledBack.");
                Assert.That(exGate.IsWriteAllowed(exSlotId), Is.False);
                Assert.That(File.Exists(exStorage.ConflictPath), Is.True, "Relocated exchange conflict artifact must be preserved.");
                Assert.That(new SlotTransactionJournalStore(exLive, _storage).Read().State, Is.EqualTo(SlotTransactionState.Publishing));
                Assert.That(ReadDocument(exLive).Payload, Is.EqualTo("v2-published"), "Coordinator must not run TryRestoreBase on exchange conflict.");
                Assert.That(File.ReadAllBytes(exStorage.ConflictPath), Is.EqualTo(v1BaseBytes));
            }

            // 5. C4-A + C1 v8: Direct legacy Coordinator caller omitting GetExpectedCandidateSha256 where candidate is overwritten
            // in-place with foreign bytes B during PersistFile (both when PersistFile fails AND when PersistFile succeeds with either
            // rejecting or accepting ValidateSlot) must protect ReadOnly, keep Prepared with empty CandidateSha256, and preserve B!
            var c1Modes = new (bool failPersist, Func<string, bool> validator)[]
            {
                (true, ValidateDocument),
                (false, _ => false),
                (false, ValidateDocument)
            };
            for (int m = 0; m < c1Modes.Length; m++)
            {
                string c4aSlotId = "slot-c4a-legacy-" + m;
                string c4aLive = Path.Combine(_temporaryRoot, $"slot-c4a-legacy-coord-{m}.sav");
                var c4aGate = new SlotWriteProtectionGate();
                Assert.That(new SlotTransactionCoordinator(_storage, c4aGate).Execute(new SlotTransactionRequest
                {
                    SlotId = c4aSlotId, LivePath = c4aLive,
                    WriteCandidate = (p, mk) => WriteDocument(p, "v1-safe", mk), ValidateSlot = ValidateDocument
                }).Success, Is.True);
                byte[] c4aOrigLive = File.ReadAllBytes(c4aLive);
                byte[] c4aRogueB = Encoding.UTF8.GetBytes("{\"Version\":1,\"Payload\":\"rogue-foreign-B\"}");
                var c4aStorage = new FailCandidatePersistAfterOverwriteStorage(_storage, c4aRogueB, c1Modes[m].failPersist);
                SlotTransactionResult c4aRes = new SlotTransactionCoordinator(c4aStorage, c4aGate).Execute(new SlotTransactionRequest
                {
                    SlotId = c4aSlotId, LivePath = c4aLive, DeferOnTransientIo = true,
                    WriteCandidate = (p, mk) => WriteDocument(p, "v2-legit", mk), ValidateSlot = c1Modes[m].validator
                });
                Assert.That(c4aRes.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly), $"Legacy Coordinator mode {m} must protect ReadOnly on in-place overwrite during PersistFile.");
                Assert.That(c4aGate.IsWriteAllowed(c4aSlotId), Is.False);
                CollectionAssert.AreEqual(c4aOrigLive, File.ReadAllBytes(c4aLive));
                Assert.That(File.Exists(c4aStorage.TamperedCandidatePath), Is.True);
                CollectionAssert.AreEqual(c4aRogueB, File.ReadAllBytes(c4aStorage.TamperedCandidatePath));
                SlotTransactionJournal c4aJournal = new SlotTransactionJournalStore(c4aLive, _storage).Read();
                Assert.That(c4aJournal.State, Is.EqualTo(SlotTransactionState.Prepared));
                Assert.That(string.IsNullOrEmpty(c4aJournal.CandidateSha256), Is.True);
            }
        }

        private sealed class FailCandidatePersistAfterOverwriteStorage : ISlotTransactionStorage
        {
            private readonly FileSlotTransactionStorage _inner;
            private readonly byte[] _rogueBytes;
            private readonly bool _failPersist;
            public string TamperedCandidatePath { get; private set; }
            public FailCandidatePersistAfterOverwriteStorage(FileSlotTransactionStorage inner, byte[] rogueBytes, bool failPersist = true) { _inner = inner; _rogueBytes = rogueBytes; _failPersist = failPersist; }
            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
            public SlotStorageOperationResult PersistDirectoryIfSupported(string dir) => _inner.PersistDirectoryIfSupported(dir);
            public string CreateVerifiedRollback(string livePath, string rollbackPath) => _inner.CreateVerifiedRollback(livePath, rollbackPath);
            public void ReplaceLiveWithBackup(string cand, string live, string rb) => _inner.ReplaceLiveWithBackup(cand, live, rb);
            public bool RestoreVerifiedRollback(string rb, string live, string sha) => _inner.RestoreVerifiedRollback(rb, live, sha);
            public string ComputeSha256(string path) => _inner.ComputeSha256(path);
            public Stream OpenReadback(string path) => _inner.OpenReadback(path);
            public string Quarantine(string path, string reason) => _inner.Quarantine(path, reason);
            public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath) => _inner.EnumerateTransactionArtifacts(livePath);
            public bool FileExists(string path) => _inner.FileExists(path);
            public void DeleteFile(string path) => _inner.DeleteFile(path);
            public SlotStorageOperationResult PersistFile(string path)
            {
                if (TamperedCandidatePath == null && path != null && path.EndsWith(".candidate", StringComparison.Ordinal))
                {
                    TamperedCandidatePath = path;
                    using (var fs = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.None))
                        fs.Write(_rogueBytes, 0, _rogueBytes.Length);
                    if (_failPersist)
                        return new SlotStorageOperationResult(SlotStorageOperationStatus.Failed, "Injected persist failure after in-place overwrite", new IOException("Simulated persist failure"));
                }
                return _inner.PersistFile(path);
            }
        }

        private sealed class PostExchangeConflictStorage : ISlotVerifiedSourcePublisher
        {
            private readonly FileSlotTransactionStorage _inner;
            private readonly Func<Exception, Exception> _wrapper;
            public string ConflictPath { get; private set; }
            public PostExchangeConflictStorage(FileSlotTransactionStorage inner, Func<Exception, Exception> wrapper = null) { _inner = inner; _wrapper = wrapper; }
            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
            public SlotStorageOperationResult PersistFile(string path) => _inner.PersistFile(path);
            public SlotStorageOperationResult PersistDirectoryIfSupported(string dir) => _inner.PersistDirectoryIfSupported(dir);
            public string CreateVerifiedRollback(string livePath, string rollbackPath) => _inner.CreateVerifiedRollback(livePath, rollbackPath);
            public void ReplaceLiveWithBackup(string cand, string live, string rb) => _inner.ReplaceLiveWithBackup(cand, live, rb);
            public bool RestoreVerifiedRollback(string rb, string live, string sha) => _inner.RestoreVerifiedRollback(rb, live, sha);
            public bool RestoreVerifiedRollback(string rb, string live, string expectedRb, string expectedLive, bool allowMissing = false) => _inner.RestoreVerifiedRollback(rb, live, expectedRb, expectedLive, allowMissing);
            public string ComputeSha256(string path) => _inner.ComputeSha256(path);
            public Stream OpenReadback(string path) => _inner.OpenReadback(path);
            public string Quarantine(string path, string reason) => _inner.Quarantine(path, reason);
            public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath) => _inner.EnumerateTransactionArtifacts(livePath);
            public bool FileExists(string path) => _inner.FileExists(path);
            public void DeleteFile(string path) => _inner.DeleteFile(path);
            public ZeroEngine.Persistence.Core.VerifiedFileMutationStatus TryVerifyAndPersistFile(string path, string sha, out Exception ex) => _inner.TryVerifyAndPersistFile(path, sha, out ex);
            public ZeroEngine.Persistence.Core.VerifiedFileMutationStatus TryDeleteVerifiedFile(string path, string sha, out Exception ex) => _inner.TryDeleteVerifiedFile(path, sha, out ex);
            public ZeroEngine.Persistence.Core.VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(string src, string sha, string retired, out Exception ex) => _inner.TryRetireVerifiedCandidateBoundedPosix(src, sha, retired, out ex);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb = null, string expectedLive = null) =>
                PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive, null);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb, string expectedLive, string expectedCand)
            {
                // Simulate POSIX RENAME_EXCHANGE having already swapped candidate->live & rotated rollback,
                // relocating the mismatched old destination to .exchange-conflict.* and signaling an exchange conflict!
                byte[] oldLive = File.ReadAllBytes(live);
                _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive, expectedCand);
                ConflictPath = live + ZeroEngine.Persistence.Core.AtomicFileOps.ExchangeConflictInfix + "test";
                File.WriteAllBytes(ConflictPath, oldLive);
                var ex = new InvalidDataException("Swapped-out destination did not match pre-exchange identity/digest.");
                ex.Data["ZeroEngine.Persistence.AtomicExchangeConflict"] = true;
                throw _wrapper != null ? _wrapper(ex) : ex;
            }
        }

        private void WritePublishingCrashJournal(string livePath, string slotId, string txId, long seq, string baseSha, string candSha, string candName, string rbName)
        {
            var js = new SlotTransactionJournalStore(livePath, _storage);
            var j = new SlotTransactionJournal
            {
                JournalSchemaVersion = 1, SlotId = slotId, TransactionId = txId, SlotTransactionSequence = seq,
                State = SlotTransactionState.Prepared, BaseLiveSha256 = baseSha, TargetSaveSchemaVersion = 1,
                LastDurableStep = "Prepared", CandidateFileName = candName, RollbackFileName = rbName
            };
            js.Write(j);
            j.CandidateSha256 = candSha; j.State = SlotTransactionState.CandidateWritten; j.LastDurableStep = "CandidateWritten"; js.Write(j);
            j.State = SlotTransactionState.CandidateValidated; j.LastDurableStep = "CandidateValidated"; js.Write(j);
            j.RollbackSha256 = baseSha; j.State = SlotTransactionState.Publishing; j.LastDurableStep = "Publishing"; js.Write(j);
        }

        private sealed class InterceptRollbackVerifyStorage : IExtendedSlotTransactionStorage, ISlotVerifiedSourcePublisher
        {
            private readonly FileSlotTransactionStorage _inner;
            private readonly string _rollbackPath;
            private readonly Func<Exception> _onVerifyRollback;
            public InterceptRollbackVerifyStorage(FileSlotTransactionStorage inner, string rollbackPath, Func<Exception> onVerifyRollback)
            { _inner = inner; _rollbackPath = rollbackPath; _onVerifyRollback = onVerifyRollback; }
            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
            public SlotStorageOperationResult PersistFile(string path) => _inner.PersistFile(path);
            public SlotStorageOperationResult PersistDirectoryIfSupported(string dir) => _inner.PersistDirectoryIfSupported(dir);
            public string CreateVerifiedRollback(string livePath, string rollbackPath) => _inner.CreateVerifiedRollback(livePath, rollbackPath);
            public void ReplaceLiveWithBackup(string cand, string live, string rb) => _inner.ReplaceLiveWithBackup(cand, live, rb);
            public bool RestoreVerifiedRollback(string rb, string live, string sha) => _inner.RestoreVerifiedRollback(rb, live, sha);
            public bool RestoreVerifiedRollback(string rb, string live, string expectedRb, string expectedLive, bool allowMissing = false) => _inner.RestoreVerifiedRollback(rb, live, expectedRb, expectedLive, allowMissing);
            public string ComputeSha256(string path) => _inner.ComputeSha256(path);
            public Stream OpenReadback(string path) => _inner.OpenReadback(path);
            public string Quarantine(string path, string reason) => _inner.Quarantine(path, reason);
            public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath) => _inner.EnumerateTransactionArtifacts(livePath);
            public bool FileExists(string path) => _inner.FileExists(path);
            public void DeleteFile(string path) => _inner.DeleteFile(path);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb = null, string expectedLive = null) =>
                _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb, string expectedLive, string expectedCand) =>
                _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive, expectedCand);
            public ZeroEngine.Persistence.Core.VerifiedFileMutationStatus TryDeleteVerifiedFile(string path, string sha, out Exception ex) => _inner.TryDeleteVerifiedFile(path, sha, out ex);
            public ZeroEngine.Persistence.Core.VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(string src, string sha, string retired, out Exception ex) => _inner.TryRetireVerifiedCandidateBoundedPosix(src, sha, retired, out ex);
            public ZeroEngine.Persistence.Core.VerifiedFileMutationStatus TryVerifyAndPersistFile(string path, string expectedSha256, out Exception transientCause)
            {
                if (SlotTransactionPaths.PathComparer.Equals(Path.GetFullPath(path), Path.GetFullPath(_rollbackPath)))
                {
                    Exception injected = _onVerifyRollback();
                    if (injected != null) { transientCause = injected; return ZeroEngine.Persistence.Core.VerifiedFileMutationStatus.TransientUnavailable; }
                }
                return _inner.TryVerifyAndPersistFile(path, expectedSha256, out transientCause);
            }
        }

        private static SlotTransactionMarker ReadLiveMarker(string path)
        {
            SampleSlotDocument doc = ReadDocument(path);
            if (doc?.Marker == null || string.IsNullOrEmpty(doc.Marker.TransactionId))
                return null;
            return doc.Marker;
        }

        [Serializable]
        private sealed class SampleSlotDocument
        {
            public int Version = 1;
            public string Payload;
            public SlotTransactionMarker Marker;
        }

        private sealed class InMemoryPipelineBackend : ISaveSlotBackend<string>
        {
            private readonly Dictionary<string, SaveSlotPayload<string>> _slots =
                new Dictionary<string, SaveSlotPayload<string>>(StringComparer.Ordinal);

            public void Seed(string slotId, SaveSlotPayload<string> payload) => _slots[slotId] = payload;
            public bool Contains(string slotId) => _slots.ContainsKey(slotId);

            public Task<SaveSlotBackendWriteResult> SaveAsync(
                string slotId,
                SaveSlotPayload<string> payload,
                System.Threading.CancellationToken cancellationToken)
            {
                _slots[slotId] = payload;
                return Task.FromResult(SaveSlotBackendWriteResult.Saved());
            }

            public Task<SaveSlotReadResult<string>> LoadAsync(
                string slotId,
                System.Threading.CancellationToken cancellationToken)
            {
                return Task.FromResult(_slots.TryGetValue(slotId, out var payload)
                    ? SaveSlotReadResult<string>.Loaded(payload)
                    : SaveSlotReadResult<string>.Missing());
            }

            public Task<SaveSlotBackendDeleteResult> DeleteAsync(
                string slotId,
                System.Threading.CancellationToken cancellationToken)
            {
                _slots.Remove(slotId);
                return Task.FromResult(SaveSlotBackendDeleteResult.Deleted());
            }
        }
    }
}
