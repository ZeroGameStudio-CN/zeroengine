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
            string secondRollback = SlotTransactionPaths.Rollback(livePath, second.Journal.TransactionId);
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
            Assert.That(File.Exists(secondRollback), Is.False, "superseded rollback should be pruned");
            string thirdRollback = SlotTransactionPaths.Rollback(livePath, third.Journal.TransactionId);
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

            SlotTransactionRecoveryResult first = recovery.Recover(slotId, livePath, ValidateDocument);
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
                    snapshotRollback = File.ReadAllBytes(SlotTransactionPaths.Rollback(sourceLive, journal.TransactionId));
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
