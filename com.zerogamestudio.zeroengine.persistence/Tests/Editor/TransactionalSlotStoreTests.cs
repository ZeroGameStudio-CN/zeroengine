using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Persistence.Core;

namespace ZeroEngine.Persistence.Tests
{
    public sealed class TransactionalSlotStoreTests
    {
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "ze-tx-store-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        [Serializable]
        private sealed class PlayerSummaryDto
        {
            public string Name;
            public int Runs;
        }

        private sealed class NonSerializableClass { public int X; }

        [Test]
        public void Store_BinaryCodec_CommitsPartialUpdatesRecoversAndPersistsUnityDtos()
        {
            var codec = new BinarySlotCodec(maxSupportedSchemaVersion: 1, customSerializer: new UnityJsonSlotValueSerializer());
            var store = new TransactionalSlotStore(_tempDir, codec);

            Assert.That(store.Probe(1).IsMissing, Is.True);
            Assert.That(store.Read<int>(1, "gold").IsMissing, Is.True);

            SlotTransactionResult r1 = store.Commit(1, new SlotChangeSetBuilder()
                .Set("gold", 500)
                .Set("summary", new PlayerSummaryDto { Name = "Yue", Runs = 3 })
                .Freeze());
            Assert.That(r1.Success, Is.True, r1.Error);

            SlotTransactionResult r2 = store.Commit(1, new SlotChangeSetBuilder().Set("gold", 850).Freeze());
            Assert.That(r2.Success, Is.True, r2.Error);

            var reopened = new TransactionalSlotStore(_tempDir, codec);
            SlotTransactionRecoveryResult rec = reopened.Recover(1);
            Assert.That(rec.Success, Is.True, rec.Error);
            Assert.That(reopened.Read<int>(1, "gold").Value, Is.EqualTo(850));
            PlayerSummaryDto summary = reopened.Read<PlayerSummaryDto>(1, "summary").Value;
            Assert.That(summary.Name, Is.EqualTo("Yue"));
            Assert.That(summary.Runs, Is.EqualTo(3));

            SlotProbeResult probe = reopened.Probe(1);
            Assert.That(probe.IsReadable, Is.True);
            Assert.That(probe.HasTransactionMetadata, Is.True);
            Assert.That(probe.TransactionMetadata.SlotTransactionSequence, Is.EqualTo(2L));
        }

        [Test]
        public void Store_C1_ZeroByteLiveFile_IsCorruptRefusesIncrementalCommitAndPreservesRollback()
        {
            var codec = new BinarySlotCodec(1);
            var store = new TransactionalSlotStore(_tempDir, codec);
            Assert.That(store.Commit(1, new SlotChangeSetBuilder().Set("gold", 100).Freeze()).Success, Is.True);
            SlotTransactionResult second = store.Commit(1, new SlotChangeSetBuilder().Set("gold", 200).Freeze());
            Assert.That(second.Success, Is.True);

            string livePath = store.GetSlotPath(1);
            string rollbackPath = SlotTransactionPaths.ResolveSibling(livePath, second.Journal.RollbackFileName);
            byte[] rollbackBytes = File.ReadAllBytes(rollbackPath);

            // Corrupt live into an existing 0-byte file.
            File.WriteAllBytes(livePath, Array.Empty<byte>());

            Assert.That(store.Probe(1).IsCorrupt, Is.True);
            Assert.That(store.Read<int>(1, "gold").IsCorrupt, Is.True);

            SlotTransactionResult inc = store.Commit(1, new SlotChangeSetBuilder().Set("gold", 999).Freeze());
            Assert.That(inc.Success, Is.False);
            Assert.That(inc.Status, Is.EqualTo(SlotTransactionStatus.Failed));
            Assert.That(File.Exists(rollbackPath), Is.True, "Last valid rollback must be preserved.");
            CollectionAssert.AreEqual(rollbackBytes, File.ReadAllBytes(rollbackPath));
            Assert.That(new FileInfo(livePath).Length, Is.EqualTo(0));
        }

        [Test]
        public void Store_I1_UnifiedSchemaLimitAndRefusesImplicitSchemaDowngrade()
        {
            var v2Codec = new BinarySlotCodec(maxSupportedSchemaVersion: 2);
            var store = new TransactionalSlotStore(_tempDir, v2Codec);
            Assert.That(store.MaxSupportedSchemaVersion, Is.EqualTo(2));
            Assert.That(store.Commit(1, new SlotChangeSetBuilder().WithSchemaVersion(2).Set("k", "v2").Freeze()).Success, Is.True);

            // Incremental v1 write over v2 slot must be refused without ClearExisting.
            SlotTransactionResult downgrade = store.Commit(1, new SlotChangeSetBuilder().WithSchemaVersion(1).Set("k", "v1").Freeze());
            Assert.That(downgrade.Success, Is.False);
            Assert.That(downgrade.Status, Is.EqualTo(SlotTransactionStatus.Failed));
            Assert.That(store.Probe(1).SchemaVersion, Is.EqualTo(2));
            Assert.That(store.Read<string>(1, "k").Value, Is.EqualTo("v2"));
        }

        [Test]
        public void Store_FutureSchemaSlot_LatchesReadOnlyUnknownSchemaOnRecoverAndCommitWithoutMutatingDisk()
        {
            string slotPath = Path.Combine(_tempDir, "Slot_2.zebin");
            var futureCodec = new BinarySlotCodec(maxSupportedSchemaVersion: 9);
            using (var ms = new MemoryStream())
            {
                futureCodec.Encode(null, new SlotChangeSetBuilder().WithSchemaVersion(9).Set("futureKey", "v9").Freeze(), ms);
                File.WriteAllBytes(slotPath, ms.ToArray());
            }
            byte[] originalBytes = File.ReadAllBytes(slotPath);

            var currentStore = new TransactionalSlotStore(_tempDir, new BinarySlotCodec(maxSupportedSchemaVersion: 1));
            SlotTransactionRecoveryResult rec = currentStore.Recover(2);
            Assert.That(rec.Success, Is.False);
            Assert.That(rec.IsReadOnly, Is.True);
            Assert.That(currentStore.WriteProtection.TryGetProtection(currentStore.GetSlotId(2), out var prot), Is.True);
            Assert.That(prot.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyUnknownSchema));
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(slotPath));

            var directStore = new TransactionalSlotStore(_tempDir, new BinarySlotCodec(maxSupportedSchemaVersion: 1));
            SlotTransactionResult commitRes = directStore.Commit(2, new SlotChangeSetBuilder().Set("a", 1).Freeze());
            Assert.That(commitRes.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(directStore.WriteProtection.TryGetProtection(directStore.GetSlotId(2), out var directProt), Is.True);
            Assert.That(directProt.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyUnknownSchema));
            CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(slotPath));
        }

        [Test]
        public void Store_C2_PostPublishThirdPartyFutureSchema_IsPreservedAndHardProtected()
        {
            var v1Codec = new BinarySlotCodec(1);
            var v9Codec = new BinarySlotCodec(9);
            byte[] v9Bytes;
            using (var ms = new MemoryStream())
            {
                v9Codec.Encode(null, new SlotChangeSetBuilder().WithSchemaVersion(9).Set("future", 99).Freeze(), ms);
                v9Bytes = ms.ToArray();
            }

            var innerStorage = new FileSlotTransactionStorage();
            var interceptStorage = new PostPublishLiveReplacerStorage(innerStorage, v9Bytes);
            var options = new TransactionalSlotStoreOptions { SaveDirectory = _tempDir };
            var store = new TransactionalSlotStore(options, new SlotCodecRegistry(v1Codec), interceptStorage);

            // Seed v1 live
            Assert.That(store.Commit(5, new SlotChangeSetBuilder().Set("gold", 10).Freeze()).Success, Is.True);

            // Second commit publishes candidate, then simulated third party replaces live with v9 before verify.
            interceptStorage.Arm();
            SlotTransactionResult res = store.Commit(5, new SlotChangeSetBuilder().Set("gold", 20).Freeze());

            Assert.That(res.Success, Is.False);
            Assert.That(res.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            CollectionAssert.AreEqual(v9Bytes, File.ReadAllBytes(store.GetSlotPath(5)), "Third-party future-schema live must never be overwritten by rollback.");
            Assert.That(store.WriteProtection.TryGetProtection(store.GetSlotId(5), out var prot), Is.True);
            Assert.That(prot.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyUnknownSchema));

            // I17: First-time creation (Base == Missing) must ALSO latch ReadOnlyUnknownSchema on third-party future live!
            interceptStorage.Arm();
            SlotTransactionResult firstCreateRes = store.Commit(7, new SlotChangeSetBuilder().Set("gold", 5).Freeze());
            Assert.That(firstCreateRes.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            CollectionAssert.AreEqual(v9Bytes, File.ReadAllBytes(store.GetSlotPath(7)));
            Assert.That(store.WriteProtection.TryGetProtection(store.GetSlotId(7), out var firstProt), Is.True);
            Assert.That(firstProt.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyUnknownSchema));
        }

        [Test]
        public void Store_I12_RecoversLegacyV1JournalWithOnlySlotIndexAndContinuesCommitting()
        {
            var codec = new BinarySlotCodec(3);
            var store = new TransactionalSlotStore(_tempDir, codec);
            string livePath = store.GetSlotPath(1);
            using (var fs = File.Create(livePath))
            {
                codec.Encode(null, new SlotChangeSetBuilder()
                    .WithSchemaVersion(3)
                    .WithTransactionMetadata(new SlotTransactionMetadata
                    {
                        LegacySlotIndex = 1,
                        TransactionId = "legacy-tx-001",
                        SlotTransactionSequence = 4,
                        BaseLiveSha256 = FileSlotTransactionStorage.MissingDigest,
                        SaveSchemaVersion = 3
                    })
                    .Set("gold", 777)
                    .Freeze(), fs);
            }
            string liveSha = store.Storage.ComputeSha256(livePath);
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
                "  \"LastDurableStep\": \"Publishing\",\n" +
                $"  \"CandidateFileName\": \"{Path.GetFileName(SlotTransactionPaths.Candidate(livePath, "legacy-tx-001"))}\",\n" +
                $"  \"RollbackFileName\": \"{Path.GetFileName(SlotTransactionPaths.Rollback(livePath, "legacy-tx-001"))}\"\n" +
                "}";
            File.WriteAllText(SlotTransactionPaths.Journal(livePath), rawV1Journal, new System.Text.UTF8Encoding(false));

            SlotTransactionRecoveryResult rec = store.Recover(1);
            Assert.That(rec.Success, Is.True, rec.Error);
            Assert.That(rec.Decision.Action, Is.EqualTo(SlotRecoveryAction.FinalizePublishedLive));
            Assert.That(store.Read<int>(1, "gold").Value, Is.EqualTo(777));
            Assert.That(store.Commit(1, new SlotChangeSetBuilder().WithSchemaVersion(3).Set("gold", 888).Freeze()).Success, Is.True);
            Assert.That(store.Read<int>(1, "gold").Value, Is.EqualTo(888));
        }

        [Test]
        public void Store_I4_InProcessLockStillSerializesRecoverAndCommitWhenCrossProcessLockDisabled()
        {
            var options = new TransactionalSlotStoreOptions
            {
                SaveDirectory = _tempDir,
                UseCrossProcessLock = false
            };
            var store = new TransactionalSlotStore(options, new SlotCodecRegistry(new BinarySlotCodec(1)));
            Assert.That(store.Commit(6, new SlotChangeSetBuilder().Set("n", 0).Freeze()).Success, Is.True);

            // Hold slot in-process lock directly on current thread; Recover/Commit on worker thread must wait.
            bool acquired = store.Locks.TryAcquireSlotExclusiveLock(6, store.GetSlotPath(6), nonBlocking: false, acquireCrossProcessFileLock: false, out var scope);
            Assert.That(acquired, Is.True);
            Assert.That(scope.HasCrossProcessExclusiveLock, Is.False);

            var recoverDone = new ManualResetEventSlim(false);
            SlotTransactionRecoveryResult workerResult = null;
            var task = Task.Run(() =>
            {
                workerResult = store.Recover(6);
                recoverDone.Set();
            });

            Assert.That(recoverDone.Wait(150), Is.False, "Recover must serialize on in-process slot gate even when UseCrossProcessLock=false.");
            scope.Dispose();
            Assert.That(task.Wait(5000), Is.True);
            Assert.That(workerResult.Success, Is.True, workerResult.Error);
        }

        [Test]
        public void Store_I9_UnityJsonSlotValueSerializer_RestrictsToSerializablePlainDtos()
        {
            var serializer = new UnityJsonSlotValueSerializer();
            Assert.That(serializer.CanHandle(typeof(PlayerSummaryDto)), Is.True);
            Assert.That(serializer.CanHandle(typeof(NonSerializableClass)), Is.False);
            Assert.That(serializer.CanHandle(typeof(List<int>)), Is.False);
            Assert.That(serializer.CanHandle(typeof(Dictionary<string, int>)), Is.False);
            Assert.That(serializer.CanHandle(typeof(int[])), Is.False);
            Assert.That(serializer.CanHandle(typeof(string)), Is.False);
            Assert.That(serializer.CanHandle(typeof(GameObject)), Is.False);
        }

        [Test]
        public void Store_TransientExclusiveLock_DefersWithoutLatchingReadOnly()
        {
            if (!HandleBoundFileOps.IsWindowsPlatform)
                Assert.Ignore("Windows file share lock semantics test.");

            var store = new TransactionalSlotStore(_tempDir, new BinarySlotCodec(1));
            Assert.That(store.Commit(3, new SlotChangeSetBuilder().Set("x", 1).Freeze()).Success, Is.True);
            string slotPath = store.GetSlotPath(3);

            using (var externalLock = new FileStream(slotPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                SlotTransactionRecoveryResult rec = store.Recover(3);
                Assert.That(rec.Success, Is.False);
                Assert.That(rec.IsTransient, Is.True);
                Assert.That(rec.IsReadOnly, Is.False);
                Assert.That(store.WriteProtection.IsWriteAllowed(store.GetSlotId(3)), Is.True);

                SlotTransactionResult commit = store.Commit(3, new SlotChangeSetBuilder().Set("x", 2).Freeze());
                Assert.That(commit.Status, Is.EqualTo(SlotTransactionStatus.Deferred));
                Assert.That(store.WriteProtection.IsWriteAllowed(store.GetSlotId(3)), Is.True);
                Assert.That(store.Read<int>(3, "x").IsTransient, Is.True);
            }

            Assert.That(store.Recover(3).Success, Is.True);
            Assert.That(store.Commit(3, new SlotChangeSetBuilder().Set("x", 2).Freeze()).Success, Is.True);
            Assert.That(store.Read<int>(3, "x").Value, Is.EqualTo(2));
        }

        [Test]
        public void WriteProtectionGate_ProtectUnknownSchema_NeverOverwritesDeletionPending()
        {
            var gate = new SlotWriteProtectionGate();
            gate.Protect("slot-1", SlotWriteBlockReason.ReadOnlyDeletionPending, "pending delete");
            gate.ProtectUnknownSchemaPreservingDeletionPending("slot-1", "future schema");

            Assert.That(gate.TryGetProtection("slot-1", out var prot), Is.True);
            Assert.That(prot.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyDeletionPending));

            gate.ProtectUnknownSchemaPreservingDeletionPending("slot-2", "future schema");
            Assert.That(gate.TryGetProtection("slot-2", out var prot2), Is.True);
            Assert.That(prot2.Reason, Is.EqualTo(SlotWriteBlockReason.ReadOnlyUnknownSchema));
        }

        [Test]
        public void Store_RealCrashDuringPublishing_RecoverRetriesPublishAndReachesCleaned()
        {
            var codec = new BinarySlotCodec(1);
            var store = new TransactionalSlotStore(_tempDir, codec);
            Assert.That(store.Commit(4, new SlotChangeSetBuilder().Set("hp", 100).Freeze()).Success, Is.True);

            string livePath = store.GetSlotPath(4);
            string baseSha = store.Storage.ComputeSha256(livePath);
            string txId = "pubcrash01";
            string candPath = SlotTransactionPaths.Candidate(livePath, txId);
            string rbPath = SlotTransactionPaths.Rollback(livePath, txId);

            using (var fs = File.Create(candPath))
            {
                codec.Encode(
                    SlotImage.LoadFromFile(livePath).Image,
                    new SlotChangeSetBuilder().Set("hp", 200).WithTransactionMetadata(new SlotTransactionMetadata
                    {
                        SlotId = store.GetSlotId(4), LegacySlotIndex = 4, TransactionId = txId,
                        SlotTransactionSequence = 2, BaseLiveSha256 = baseSha, SaveSchemaVersion = 1
                    }).Freeze(),
                    fs);
            }
            string candSha = store.Storage.ComputeSha256(candPath);

            // Advance journal all the way to Publishing (real mid-publish crash before atomic replace).
            var journalStore = new SlotTransactionJournalStore(livePath, store.Storage);
            var crashJournal = new SlotTransactionJournal
            {
                JournalSchemaVersion = 1, SlotId = store.GetSlotId(4), SlotIndex = 4, TransactionId = txId,
                SlotTransactionSequence = 2, State = SlotTransactionState.Prepared, BaseLiveSha256 = baseSha,
                TargetSaveSchemaVersion = 1, LastDurableStep = "Prepared",
                CandidateFileName = Path.GetFileName(candPath), RollbackFileName = Path.GetFileName(rbPath)
            };
            journalStore.Write(crashJournal);
            crashJournal.CandidateSha256 = candSha;
            crashJournal.State = SlotTransactionState.CandidateWritten;
            crashJournal.LastDurableStep = "CandidateWritten";
            journalStore.Write(crashJournal);
            crashJournal.State = SlotTransactionState.CandidateValidated;
            crashJournal.LastDurableStep = "CandidateValidated";
            journalStore.Write(crashJournal);
            crashJournal.RollbackSha256 = baseSha;
            crashJournal.State = SlotTransactionState.Publishing;
            crashJournal.LastDurableStep = "Publishing";
            journalStore.Write(crashJournal);

            var restarted = new TransactionalSlotStore(_tempDir, codec);
            SlotTransactionRecoveryResult rec = restarted.Recover(4);
            Assert.That(rec.Success, Is.True, rec.Error);
            Assert.That(rec.Decision.Action, Is.EqualTo(SlotRecoveryAction.RetryCandidatePublish));
            Assert.That(restarted.Read<int>(4, "hp").Value, Is.EqualTo(200));
            Assert.That(journalStore.Read().State, Is.EqualTo(SlotTransactionState.Cleaned));
            Assert.That(File.Exists(candPath), Is.False);
        }

        [Test]
        public void Store_I18_EncodingFailureDoesNotStrandEmptyCandidateOrLockSlotInPrepared()
        {
            var codec = new BinarySlotCodec(1);
            var store = new TransactionalSlotStore(_tempDir, codec);

            // Empty slot: unsupported object throws NotSupportedException during encode.
            SlotTransactionResult badFirst = store.Commit(1, new SlotChangeSetBuilder().Set("bad", new object()).Freeze());
            Assert.That(badFirst.Success, Is.False);
            Assert.That(badFirst.Status, Is.Not.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(store.WriteProtection.IsWriteAllowed(store.GetSlotId(1)), Is.True);
            Assert.That(Directory.GetFiles(_tempDir, "*.candidate"), Is.Empty, "Failed encode must not create an empty candidate artifact.");

            // Reopen store -> Recover succeeds -> subsequent valid commit succeeds cleanly!
            var reopened = new TransactionalSlotStore(_tempDir, codec);
            SlotTransactionRecoveryResult rec1 = reopened.Recover(1);
            Assert.That(rec1.Success, Is.True, rec1.Error);
            SlotTransactionResult ok1 = reopened.Commit(1, new SlotChangeSetBuilder().Set("gold", 42).Freeze());
            Assert.That(ok1.Success, Is.True, ok1.Error);
            Assert.That(reopened.Read<int>(1, "gold").Value, Is.EqualTo(42));

            // Existing slot update: unsupported object fails cleanly without stranding candidate or harming live v1.
            SlotTransactionResult badSecond = reopened.Commit(1, new SlotChangeSetBuilder().Set("bad", new object()).Freeze());
            Assert.That(badSecond.Success, Is.False);
            Assert.That(badSecond.Status, Is.Not.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(Directory.GetFiles(_tempDir, "*.candidate"), Is.Empty);

            var reopenedAgain = new TransactionalSlotStore(_tempDir, codec);
            Assert.That(reopenedAgain.Recover(1).Success, Is.True);
            Assert.That(reopenedAgain.Read<int>(1, "gold").Value, Is.EqualTo(42));
            Assert.That(reopenedAgain.Commit(1, new SlotChangeSetBuilder().Set("gold", 99).Freeze()).Success, Is.True);
            Assert.That(reopenedAgain.Read<int>(1, "gold").Value, Is.EqualTo(99));
        }

        [Test]
        public void Store_C4A_CandidateReplacedBetweenPersistAndFirstReadback_ProtectsReadOnlyWithoutRecordingForeignDigest()
        {
            var codec = new BinarySlotCodec(1);
            byte[] validMarkerlessB;
            using (var ms = new MemoryStream())
            {
                codec.Encode(null, new SlotChangeSetBuilder().Set("gold", 99999).Freeze(), ms);
                validMarkerlessB = ms.ToArray();
            }

            var innerStorage = new FileSlotTransactionStorage();
            var tamperStorage = new PostPersistCandidateReplacerStorage(innerStorage, validMarkerlessB);
            var store = new TransactionalSlotStore(new TransactionalSlotStoreOptions { SaveDirectory = _tempDir },
                new SlotCodecRegistry(codec), tamperStorage);

            // Seed legitimate v1 live slot
            Assert.That(store.Commit(1, new SlotChangeSetBuilder().Set("gold", 100).Freeze()).Success, Is.True);
            string livePath = store.GetSlotPath(1);
            byte[] originalLiveBytes = File.ReadAllBytes(livePath);

            // Arm candidate swap right after PersistFile(candidatePath) and BEFORE ValidateCandidateWithSha!
            tamperStorage.Arm();
            SlotTransactionResult res = store.Commit(1, new SlotChangeSetBuilder().Set("gold", 200).Freeze());

            Assert.That(res.Success, Is.False);
            Assert.That(res.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            CollectionAssert.AreEqual(originalLiveBytes, File.ReadAllBytes(livePath), "Rogue candidate B must NEVER be promoted.");
            Assert.That(tamperStorage.LastTamperedCandidatePath, Is.Not.Null);
            CollectionAssert.AreEqual(validMarkerlessB, File.ReadAllBytes(tamperStorage.LastTamperedCandidatePath), "Foreign candidate B must be preserved for arbitration.");
            SlotTransactionJournal journal = new SlotTransactionJournalStore(livePath, innerStorage).Read();
            Assert.That(journal.State, Is.EqualTo(SlotTransactionState.Prepared), "Foreign candidate SHA must NEVER be written to CandidateWritten.");
            Assert.That(string.IsNullOrEmpty(journal.CandidateSha256), Is.True);

            // C4-A v6: Overwrite candidate in-place with B AND make PersistFile FAIL -> must STILL protect ReadOnly, leave Prepared, and NEVER adopt/retire B!
            var store2 = new TransactionalSlotStore(new TransactionalSlotStoreOptions { SaveDirectory = _tempDir },
                new SlotCodecRegistry(codec), tamperStorage);
            Assert.That(store2.Commit(2, new SlotChangeSetBuilder().Set("gold", 100).Freeze()).Success, Is.True);
            string livePath2 = store2.GetSlotPath(2);
            byte[] origLive2 = File.ReadAllBytes(livePath2);
            tamperStorage.Arm(failPersist: true);
            SlotTransactionResult res2 = store2.Commit(2, new SlotChangeSetBuilder().Set("gold", 200).Freeze());
            Assert.That(res2.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly), "In-place foreign overwrite during failing PersistFile must protect ReadOnly, not Deferred+Aborted.");
            CollectionAssert.AreEqual(origLive2, File.ReadAllBytes(livePath2));
            Assert.That(File.Exists(tamperStorage.LastTamperedCandidatePath), Is.True, "Foreign candidate B must NOT be retired on PersistFile failure.");
            CollectionAssert.AreEqual(validMarkerlessB, File.ReadAllBytes(tamperStorage.LastTamperedCandidatePath));
            SlotTransactionJournal journal2 = new SlotTransactionJournalStore(livePath2, innerStorage).Read();
            Assert.That(journal2.State, Is.EqualTo(SlotTransactionState.Prepared));
            Assert.That(string.IsNullOrEmpty(journal2.CandidateSha256), Is.True);
        }

        [Test]
        public void Store_I21_MidWriteDiskFullAfterCreateNew_CleansOwnPartialAndAllowsRecoveryAndCommit()
        {
            var codec = new BinarySlotCodec(1);
            var store = new TransactionalSlotStore(_tempDir, codec);
            store.CandidateStreamWriteOverrideForTests = (stream, data) =>
            {
                // Simulate writing partial bytes after CreateNew succeeded, then hitting ERROR_DISK_FULL (0x80070070).
                int partial = Math.Min(16, data.Count);
                if (partial > 0) stream.Write(data.Array, data.Offset, partial);
                stream.Flush();
                throw new IOException("Simulated mid-write disk full", unchecked((int)0x80070070));
            };

            SlotTransactionResult diskFullRes = store.Commit(1, new SlotChangeSetBuilder().Set("gold", 50).Freeze());
            Assert.That(diskFullRes.Success, Is.False);
            Assert.That(diskFullRes.Status, Is.Not.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(store.WriteProtection.IsWriteAllowed(store.GetSlotId(1)), Is.True);
            Assert.That(Directory.GetFiles(_tempDir, "*.candidate"), Is.Empty, "Own partial candidate must be atomically unlinked on mid-write disk full.");

            // Simulate space freed and process restart -> Recover succeeds -> subsequent Commit succeeds cleanly!
            var restarted = new TransactionalSlotStore(_tempDir, codec);
            Assert.That(restarted.Recover(1).Success, Is.True);
            Assert.That(restarted.Commit(1, new SlotChangeSetBuilder().Set("gold", 77).Freeze()).Success, Is.True);
            Assert.That(restarted.Read<int>(1, "gold").Value, Is.EqualTo(77));

            // Case 2 (I21 v7): Persistent ENOSPC triple failure — staging write fails, immediate staging cleanup fails,
            // AND Aborted journal write fails simultaneously, tested on BOTH an empty slot (slot 2) and an existing slot (slot 3)!
            var innerStorage = new FileSlotTransactionStorage();
            var enospcJournalStorage = new FailJournalAfterPreparedStorage(innerStorage);
            var persistentStore = new TransactionalSlotStore(
                new TransactionalSlotStoreOptions { SaveDirectory = _tempDir },
                new SlotCodecRegistry(codec), enospcJournalStorage);
            // Seed existing slot 3 cleanly before arming ENOSPC
            Assert.That(persistentStore.Commit(3, new SlotChangeSetBuilder().Set("gold", 333).Freeze()).Success, Is.True);

            persistentStore.SimulateCandidateCleanupFailureForTests = true;
            persistentStore.CandidateStreamWriteOverrideForTests = (stream, data) =>
            {
                int partial = Math.Min(16, data.Count);
                if (partial > 0) stream.Write(data.Array, data.Offset, partial);
                stream.Flush();
                throw new IOException("Simulated persistent ENOSPC", unchecked((int)0x80070070));
            };

            foreach (int slotIdx in new[] { 2, 3 })
            {
                enospcJournalStorage.FailNextNonPreparedJournalWrite();
                SlotTransactionResult tripleFailRes = persistentStore.Commit(slotIdx, new SlotChangeSetBuilder().Set("gold", 999).Freeze());
                Assert.That(tripleFailRes.Success, Is.False);
                Assert.That(tripleFailRes.Status, Is.EqualTo(SlotTransactionStatus.Deferred), $"Slot {slotIdx} must Defer on persistent ENOSPC, never ReadOnly.");
                Assert.That(persistentStore.WriteProtection.IsWriteAllowed(persistentStore.GetSlotId(slotIdx)), Is.True);
                Assert.That(Directory.GetFiles(_tempDir, "*.candidate"), Is.Empty, "Isolated staging must never create a partial .candidate file on ENOSPC.");
                Assert.That(new SlotTransactionJournalStore(persistentStore.GetSlotPath(slotIdx), innerStorage).Read().State,
                    Is.EqualTo(SlotTransactionState.Prepared), "Test must prove Aborted journal write genuinely failed, leaving Prepared on disk.");
            }
            Assert.That(Directory.GetFiles(_tempDir, ".ze-stage.*.tmp").Length, Is.EqualTo(2), "Both orphaned staging files exist before restart.");

            // Simulate space freed and process restart on clean store -> Recover succeeds on BOTH slots and Commit succeeds!
            var restarted2 = new TransactionalSlotStore(_tempDir, codec);
            Assert.That(restarted2.Recover(2).Success, Is.True, "Empty slot must recover cleanly after triple ENOSPC failure.");
            Assert.That(restarted2.Recover(3).Success, Is.True, "Existing slot must recover cleanly after triple ENOSPC failure.");
            Assert.That(restarted2.Read<int>(3, "gold").Value, Is.EqualTo(333), "Existing slot v1 live must remain intact.");
            Assert.That(restarted2.Commit(2, new SlotChangeSetBuilder().Set("gold", 88).Freeze()).Success, Is.True);
            Assert.That(restarted2.Commit(3, new SlotChangeSetBuilder().Set("gold", 444).Freeze()).Success, Is.True);
            Assert.That(restarted2.Read<int>(2, "gold").Value, Is.EqualTo(88));
            Assert.That(restarted2.Read<int>(3, "gold").Value, Is.EqualTo(444));

            // Case 3 (I1 v8): ENOSPC + immediate cleanup failure with Aborted journal persisted -> direct Commit retry WITHOUT Recover
            // (tested both same-process and cross-process restart) must verify-delete the orphaned staging file before overwriting Aborted journal!
            string i1Dir = Path.Combine(_tempDir, "i1-direct-retry");
            Directory.CreateDirectory(i1Dir);
            var i1Store = new TransactionalSlotStore(i1Dir, codec);
            i1Store.SimulateCandidateCleanupFailureForTests = true;
            i1Store.CandidateStreamWriteOverrideForTests = (stream, data) =>
            {
                stream.Write(data.Array, data.Offset, Math.Min(16, data.Count));
                stream.Flush();
                throw new IOException("Simulated ENOSPC with Aborted journal intact", unchecked((int)0x80070070));
            };
            Assert.That(i1Store.Commit(1, new SlotChangeSetBuilder().Set("gold", 1).Freeze()).Status, Is.EqualTo(SlotTransactionStatus.Deferred));
            Assert.That(Directory.GetFiles(i1Dir, ".ze-stage.*.tmp").Length, Is.EqualTo(1));
            // Cross-process direct Commit retry without Recover!
            var i1Restarted = new TransactionalSlotStore(i1Dir, codec);
            Assert.That(i1Restarted.Commit(1, new SlotChangeSetBuilder().Set("gold", 555).Freeze()).Success, Is.True);
            Assert.That(Directory.GetFiles(i1Dir, ".ze-stage.*.tmp"), Is.Empty, "Verified orphaned staging file must be cleaned before overwriting Aborted journal.");
            Assert.That(i1Restarted.Read<int>(1, "gold").Value, Is.EqualTo(555));

            // Case 4 (C2 v8): Foreign files at staging paths must NEVER be deleted — neither on SourceMismatch promote failure nor on Recover after Cleaned!
            string c2Dir = Path.Combine(_tempDir, "c2-foreign-stage");
            Directory.CreateDirectory(c2Dir);
            var c2Store = new TransactionalSlotStore(c2Dir, codec);
            Assert.That(c2Store.Commit(1, new SlotChangeSetBuilder().Set("gold", 10).Freeze()).Success, Is.True);
            string cleanedTxId = new SlotTransactionJournalStore(c2Store.GetSlotPath(1), innerStorage).Read().TransactionId;
            string foreignAtCleanedStage = Path.Combine(c2Dir, ".ze-stage." + cleanedTxId + ".tmp");
            byte[] foreignCleanedBytes = System.Text.Encoding.UTF8.GetBytes("precious-foreign-cleaned-stage");
            File.WriteAllBytes(foreignAtCleanedStage, foreignCleanedBytes);
            Assert.That(new TransactionalSlotStore(c2Dir, codec).Recover(1).Success, Is.True);
            Assert.That(File.Exists(foreignAtCleanedStage), Is.True, "Recover must NEVER blindly delete foreign staging file matching Cleaned txId.");
            CollectionAssert.AreEqual(foreignCleanedBytes, File.ReadAllBytes(foreignAtCleanedStage));

            byte[] foreignSwappedBytes = System.Text.Encoding.UTF8.GetBytes("precious-foreign-swapped-before-promote");
            string swappedStagePath = null;
            c2Store.BeforeStagingPromoteForTests = stPath =>
            {
                swappedStagePath = stPath;
                File.WriteAllBytes(stPath, foreignSwappedBytes);
            };
            SlotTransactionResult swapRes = c2Store.Commit(1, new SlotChangeSetBuilder().Set("gold", 20).Freeze());
            Assert.That(swapRes.Status, Is.EqualTo(SlotTransactionStatus.ReadOnly));
            Assert.That(File.Exists(swappedStagePath), Is.True, "SourceMismatch promote failure must NEVER delete replaced foreign staging file.");
            CollectionAssert.AreEqual(foreignSwappedBytes, File.ReadAllBytes(swappedStagePath));
            Assert.That(new TransactionalSlotStore(c2Dir, codec).Recover(1).Success, Is.True);
            Assert.That(File.Exists(swappedStagePath), Is.True, "Restart Recover must ALSO preserve foreign staging file.");
            CollectionAssert.AreEqual(foreignSwappedBytes, File.ReadAllBytes(swappedStagePath));
        }

        private sealed class FailJournalAfterPreparedStorage : ISlotVerifiedSourcePublisher
        {
            private readonly FileSlotTransactionStorage _inner;
            private bool _failNonPreparedJournal;
            public FailJournalAfterPreparedStorage(FileSlotTransactionStorage inner) => _inner = inner;
            public void FailNextNonPreparedJournalWrite() => _failNonPreparedJournal = true;
            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
            public SlotStorageOperationResult PersistDirectoryIfSupported(string dir) => _inner.PersistDirectoryIfSupported(dir);
            public string CreateVerifiedRollback(string livePath, string rollbackPath) => _inner.CreateVerifiedRollback(livePath, rollbackPath);
            public void ReplaceLiveWithBackup(string cand, string live, string rb) => _inner.ReplaceLiveWithBackup(cand, live, rb);
            public bool RestoreVerifiedRollback(string rb, string live, string sha) => _inner.RestoreVerifiedRollback(rb, live, sha);
            public bool RestoreVerifiedRollback(string rb, string live, string expectedRb, string expectedLive, bool allowMissing = false) => _inner.RestoreVerifiedRollback(rb, live, expectedRb, expectedLive, allowMissing);
            public string ComputeSha256(string path) => _inner.ComputeSha256(path);
            public Stream OpenReadback(string path)
            {
                if (_failNonPreparedJournal && path != null &&
                    path.EndsWith(SlotTransactionPaths.JournalSuffix, StringComparison.OrdinalIgnoreCase) &&
                    _inner.FileExists(path))
                {
                    string json = File.ReadAllText(SlotTransactionPaths.ToFileAccessPath(path));
                    var j = JsonUtility.FromJson<SlotTransactionJournal>(json);
                    if (j != null && j.State == SlotTransactionState.Prepared)
                    {
                        _failNonPreparedJournal = false;
                        throw new IOException("Simulated ENOSPC blocking Aborted journal write", unchecked((int)0x80070070));
                    }
                }
                return _inner.OpenReadback(path);
            }
            public string Quarantine(string path, string reason) => _inner.Quarantine(path, reason);
            public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath) => _inner.EnumerateTransactionArtifacts(livePath);
            public bool FileExists(string path) => _inner.FileExists(path);
            public void DeleteFile(string path) => _inner.DeleteFile(path);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb = null, string expectedLive = null) => _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb, string expectedLive, string expectedCand) => _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive, expectedCand);
            public VerifiedFileMutationStatus TryVerifyAndPersistFile(string path, string sha, out Exception ex) => _inner.TryVerifyAndPersistFile(path, sha, out ex);
            public VerifiedFileMutationStatus TryDeleteVerifiedFile(string path, string sha, out Exception ex) => _inner.TryDeleteVerifiedFile(path, sha, out ex);
            public VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(string src, string sha, string retired, out Exception ex) => _inner.TryRetireVerifiedCandidateBoundedPosix(src, sha, retired, out ex);
            public SlotStorageOperationResult PersistFile(string path) => _inner.PersistFile(path);
        }

        private sealed class PostPersistCandidateReplacerStorage : ISlotVerifiedSourcePublisher
        {
            private readonly FileSlotTransactionStorage _inner;
            private readonly byte[] _rogueCandidateBytes;
            private bool _armed, _failPersist;
            public string LastTamperedCandidatePath { get; private set; }
            public PostPersistCandidateReplacerStorage(FileSlotTransactionStorage inner, byte[] rogueBytes) { _inner = inner; _rogueCandidateBytes = rogueBytes; }
            public void Arm(bool failPersist = false) { _armed = true; _failPersist = failPersist; }
            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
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
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb = null, string expectedLive = null) => _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive);
            public void PublishCandidate(string cand, string live, string rb, SlotPublishMode mode, string expectedRb, string expectedLive, string expectedCand) => _inner.PublishCandidate(cand, live, rb, mode, expectedRb, expectedLive, expectedCand);
            public VerifiedFileMutationStatus TryVerifyAndPersistFile(string path, string expectedSha256, out Exception ex) => _inner.TryVerifyAndPersistFile(path, expectedSha256, out ex);
            public VerifiedFileMutationStatus TryDeleteVerifiedFile(string path, string expectedSha256, out Exception ex) => _inner.TryDeleteVerifiedFile(path, expectedSha256, out ex);
            public VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(string src, string sha, string retired, out Exception ex) => _inner.TryRetireVerifiedCandidateBoundedPosix(src, sha, retired, out ex);
            public SlotStorageOperationResult PersistFile(string path)
            {
                SlotStorageOperationResult res = _inner.PersistFile(path);
                if (_armed && path != null && path.EndsWith(".candidate", StringComparison.Ordinal))
                {
                    bool shouldFail = _failPersist;
                    _armed = false; _failPersist = false;
                    LastTamperedCandidatePath = path;
                    // In-place overwrite keeping OS FileId identical to test C4-A digest enforcement!
                    using (var fs = new FileStream(path, FileMode.Truncate, FileAccess.Write, FileShare.None))
                        fs.Write(_rogueCandidateBytes, 0, _rogueCandidateBytes.Length);
                    if (shouldFail)
                        return new SlotStorageOperationResult(SlotStorageOperationStatus.Failed, "Simulated persist failure after overwrite", new IOException("Simulated persist I/O error"));
                }
                return res;
            }
        }

        private sealed class PostPublishLiveReplacerStorage : IExtendedSlotTransactionStorage
        {
            private readonly FileSlotTransactionStorage _inner;
            private readonly byte[] _replacementBytes;
            private bool _armed;

            public PostPublishLiveReplacerStorage(FileSlotTransactionStorage inner, byte[] replacementBytes)
            {
                _inner = inner;
                _replacementBytes = replacementBytes;
            }

            public void Arm() => _armed = true;
            public SlotStorageCapabilities Capabilities => _inner.Capabilities;
            public void CreateCandidateFromLive(string livePath, string candidatePath) => _inner.CreateCandidateFromLive(livePath, candidatePath);
            public SlotStorageOperationResult PersistFile(string path) => _inner.PersistFile(path);
            public SlotStorageOperationResult PersistDirectoryIfSupported(string dir) => _inner.PersistDirectoryIfSupported(dir);
            public string CreateVerifiedRollback(string livePath, string rollbackPath) => _inner.CreateVerifiedRollback(livePath, rollbackPath);
            public void ReplaceLiveWithBackup(string cand, string live, string rb) => _inner.ReplaceLiveWithBackup(cand, live, rb);
            public bool RestoreVerifiedRollback(string rb, string live, string sha) => _inner.RestoreVerifiedRollback(rb, live, sha);
            public bool RestoreVerifiedRollback(string rb, string live, string expectedRb, string expectedLive, bool allowMissing = false) =>
                _inner.RestoreVerifiedRollback(rb, live, expectedRb, expectedLive, allowMissing);
            public string ComputeSha256(string path) => _inner.ComputeSha256(path);
            public Stream OpenReadback(string path) => _inner.OpenReadback(path);
            public string Quarantine(string path, string reason) => _inner.Quarantine(path, reason);
            public IReadOnlyList<string> EnumerateTransactionArtifacts(string livePath) => _inner.EnumerateTransactionArtifacts(livePath);
            public bool FileExists(string path) => _inner.FileExists(path);
            public void DeleteFile(string path) => _inner.DeleteFile(path);
            public VerifiedFileMutationStatus TryVerifyAndPersistFile(string path, string expectedSha256, out Exception transientCause) =>
                _inner.TryVerifyAndPersistFile(path, expectedSha256, out transientCause);
            public VerifiedFileMutationStatus TryDeleteVerifiedFile(string path, string expectedSha256, out Exception transientCause) =>
                _inner.TryDeleteVerifiedFile(path, expectedSha256, out transientCause);
            public VerifiedFileMutationStatus TryRetireVerifiedCandidateBoundedPosix(string src, string sha, string retired, out Exception transientCause) =>
                _inner.TryRetireVerifiedCandidateBoundedPosix(src, sha, retired, out transientCause);

            public void PublishCandidate(string candidatePath, string livePath, string rollbackPath, SlotPublishMode mode,
                string expectedExistingRollbackSha256 = null, string expectedLiveSha256 = null)
            {
                _inner.PublishCandidate(candidatePath, livePath, rollbackPath, mode, expectedExistingRollbackSha256, expectedLiveSha256);
                if (_armed)
                {
                    _armed = false;
                    File.WriteAllBytes(livePath, _replacementBytes);
                }
            }
        }
    }
}
