using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ZGS.Analytics.Tests.Editor
{
    [TestFixture]
    public sealed class ArtifactUploadV2Tests
    {
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "zgs_artifact_v2_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            ArtifactUploadService._testPutTargetValidatorOverride = null;
            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, true);
            }
            catch { }
        }

        [Test]
        public void PresignedPutValidation_EnforcesExactBucketHostPathAndSignedHeaders()
        {
            const string bucket = "zgs-uploads-1250000000";
            const string subId = "11111111111111111111111111111101";
            const string attId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            string sig = new string('f', 40);
            string validUrl =
                $"https://{bucket}.cos.ap-shanghai.myqcloud.com/staging/prod/feedback/POB/{subId}/{attId}.bin" +
                $"?q-sign-algorithm=sha1&q-ak=AKID&q-sign-time=1;2&q-key-time=1;2" +
                $"&q-header-list=content-length;content-md5;content-type;host&q-url-param-list=&q-signature={sig}";

            Assert.IsTrue(ArtifactTransportPolicy.TryValidatePresignedPutTarget(
                validUrl, bucket, "prod", "feedback", "POB", subId, attId, 1024, "AAAAAAAAAAAAAAAAAAAAAA==", "application/zip",
                out string okReason), okReason);

            // Wrong host rejected
            string badHostUrl = validUrl.Replace(bucket, "evil-bucket-1250000000");
            Assert.IsFalse(ArtifactTransportPolicy.TryValidatePresignedPutTarget(
                badHostUrl, bucket, "prod", "feedback", "POB", subId, attId, 1024, "AAAAAAAAAAAAAAAAAAAAAA==", "application/zip",
                out string hostReason));
            Assert.AreEqual("presigned_host_mismatch", hostReason);

            // HTTP (non-HTTPS) rejected
            Assert.IsFalse(ArtifactTransportPolicy.TryValidatePresignedPutTarget(
                validUrl.Replace("https://", "http://"), bucket, "prod", "feedback", "POB", subId, attId, 1024, "AAAAAAAAAAAAAAAAAAAAAA==", "application/zip",
                out string schemeReason));
            Assert.AreEqual("presigned_url_not_https", schemeReason);

            // Cross-domain canary URL rejected when expecting prod
            Assert.IsFalse(ArtifactTransportPolicy.TryValidatePresignedPutTarget(
                validUrl.Replace("/staging/prod/", "/staging/canary/"), bucket, "prod", "feedback", "POB", subId, attId, 1024, "AAAAAAAAAAAAAAAAAAAAAA==", "application/zip",
                out string pathReason));
            Assert.AreEqual("presigned_path_mismatch", pathReason);

            // Missing content-md5 in q-header-list rejected
            Assert.IsFalse(ArtifactTransportPolicy.TryValidatePresignedPutTarget(
                validUrl.Replace("content-length;content-md5;content-type;host", "content-length;content-type;host"),
                bucket, "prod", "feedback", "POB", subId, attId, 1024, "AAAAAAAAAAAAAAAAAAAAAA==", "application/zip",
                out string hdrReason));
            Assert.AreEqual("presigned_missing_required_signed_headers", hdrReason);
        }

        [Test]
        public void DynamicTransferBudgets_AlignWithV13FloorAndCaps()
        {
            Assert.AreEqual(90, ArtifactTransportPolicy.ComputeCosPutTimeoutSeconds(0));
            Assert.AreEqual(91, ArtifactTransportPolicy.ComputeCosPutTimeoutSeconds(1024));
            Assert.AreEqual(480, ArtifactTransportPolicy.ComputeCosPutTimeoutSeconds(50L * 1024 * 1024));
            Assert.AreEqual(210, ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(15L * 1024 * 1024));
            Assert.AreEqual(300, ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(30L * 1024 * 1024));
            Assert.AreEqual(300, ArtifactTransportPolicy.ComputeLegacyPostTimeoutSeconds(35L * 1024 * 1024));
        }

        [Test]
        public void FallbackPolicy_OnlyAllowsUpTo15MiBFeedbackZipOn404OrDisabled()
        {
            var smallFb = new ArtifactUploadItem
            {
                category = ArtifactCategories.Feedback,
                contentType = "application/zip",
                payloadPath = "a.zip",
                fileSize = 15L * 1024 * 1024
            };
            Assert.IsTrue(ArtifactTransportPolicy.CanFallbackToLegacyV1(smallFb, 404, "not_found"));
            Assert.IsTrue(ArtifactTransportPolicy.CanFallbackToLegacyV1(smallFb, 503, "direct_upload_disabled"));
            // Circuit breaker & maintenance MUST NEVER fall back!
            Assert.IsFalse(ArtifactTransportPolicy.CanFallbackToLegacyV1(smallFb, 503, "upload_budget_circuit_open"));
            Assert.IsFalse(ArtifactTransportPolicy.CanFallbackToLegacyV1(smallFb, 503, "budget_exceeded"));
            Assert.IsFalse(ArtifactTransportPolicy.CanFallbackToLegacyV1(smallFb, 503, "upload_maintenance_sanitizing"));
            // 16 MiB feedback MUST NOT fall back!
            smallFb.fileSize = 16L * 1024 * 1024;
            Assert.IsFalse(ArtifactTransportPolicy.CanFallbackToLegacyV1(smallFb, 404, "not_found"));
            // crash_dump MUST NEVER fall back!
            var dump = new ArtifactUploadItem
            {
                category = ArtifactCategories.CrashDump,
                contentType = "application/octet-stream",
                payloadPath = "crash.dmp",
                fileSize = 1024
            };
            Assert.IsFalse(ArtifactTransportPolicy.CanFallbackToLegacyV1(dump, 404, "not_found"));
        }

        [Test]
        public void FiveStateReceiptParser_RespectsProtocolVersionAndGraceWindow()
        {
            string sha = new string('a', 64);
            var item = new ArtifactUploadItem
            {
                submissionId = "11111111111111111111111111111101",
                fileSha256 = sha,
                lastAttemptAt = 1000,
                activeCommitExpiresAtUtc = 2000
            };

            // Confirmed
            string confirmedJson = $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"lookup_state\":\"confirmed\",\"submission_id\":\"{item.submissionId}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt1\",\"parent_link_token\":\"plt1\",\"parent_link_expires_at\":9999}}";
            ReceiptLookupResult rConfirmed = ArtifactTransportPolicy.ParseV2ReceiptResponse(confirmedJson, item, 1500);
            Assert.AreEqual(ReceiptLookupState.Confirmed, rConfirmed.State);
            Assert.AreEqual("plt1", rConfirmed.ParentLinkToken);

            // Conflict
            string conflictJson = "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"conflict\",\"lookup_state\":\"conflict\"}";
            Assert.AreEqual(ReceiptLookupState.Conflict, ArtifactTransportPolicy.ParseV2ReceiptResponse(conflictJson, item, 1500).State);

            // InFlight
            string inflightJson = "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"in_flight\",\"lookup_state\":\"in_flight\"}";
            Assert.AreEqual(ReceiptLookupState.InFlight, ArtifactTransportPolicy.ParseV2ReceiptResponse(inflightJson, item, 1500).State);

            // DefinitelyNotReceived inside grace window (now=2050 < 2000+120) -> Indeterminate!
            string notFoundJson = "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}";
            Assert.AreEqual(ReceiptLookupState.Indeterminate, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, item, 2050).State);
            // Past grace window (now=2200 > 2120) -> DefinitelyNotReceived!
            Assert.AreEqual(ReceiptLookupState.DefinitelyNotReceived, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, item, 2200).State);

            // Unversioned legacy not_found -> ALWAYS Indeterminate!
            string legacyUnknown = "{\"receipt_version\":1,\"status\":\"unknown\"}";
            Assert.AreEqual(ReceiptLookupState.Indeterminate, ArtifactTransportPolicy.ParseV2ReceiptResponse(legacyUnknown, item, 999999).State);
        }

        [Test]
        public void FiveStateReceiptParser_ZeroLastAttemptAtStillHonorsCommitExpiryAndActiveTokenGrace()
        {
            string sha = new string('b', 64);
            string notFoundJson = "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}";

            // First-attempt crash: activeCommitExpiresAtUtc persisted before lastAttemptAt is ever set (lastAttemptAt == 0).
            var firstAttemptWithExpiry = new ArtifactUploadItem
            {
                submissionId = "11111111111111111111111111111102",
                fileSha256 = sha,
                lastAttemptAt = 0,
                activeCommitToken = "tok-first-attempt",
                activeCommitExpiresAtUtc = 2000
            };
            Assert.AreEqual(ReceiptLookupState.Indeterminate, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, firstAttemptWithExpiry, 2050).State);
            Assert.AreEqual(ReceiptLookupState.DefinitelyNotReceived, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, firstAttemptWithExpiry, 2120).State);

            // Active commit token without expiry uses bounded updatedAtUtc/createdAtUtc anchor (never infinite).
            var tokenOnlyAnchored = new ArtifactUploadItem
            {
                submissionId = "11111111111111111111111111111103",
                fileSha256 = sha,
                lastAttemptAt = 0,
                updatedAtUtc = 1000,
                activeCommitToken = "tok-no-expiry",
                activeCommitExpiresAtUtc = 0
            };
            Assert.AreEqual(ReceiptLookupState.Indeterminate, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, tokenOnlyAnchored, 1200).State);
            Assert.AreEqual(
                ReceiptLookupState.DefinitelyNotReceived,
                ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, tokenOnlyAnchored, 1000 + ArtifactTransportPolicy.MinReceiptGraceSeconds).State,
                "Token-only grace window MUST terminate once MinReceiptGraceSeconds elapses.");

            // Token-only with zero timestamps does not stall infinitely.
            var tokenOnlyZeroTime = new ArtifactUploadItem
            {
                submissionId = "11111111111111111111111111111105",
                fileSha256 = sha,
                lastAttemptAt = 0,
                updatedAtUtc = 0,
                createdAtUtc = 0,
                activeCommitToken = "tok-zero-time",
                activeCommitExpiresAtUtc = 0
            };
            Assert.AreEqual(ReceiptLookupState.DefinitelyNotReceived, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, tokenOnlyZeroTime, 5000).State);

            // No active ticket and no timestamps -> DefinitelyNotReceived.
            var idleItem = new ArtifactUploadItem
            {
                submissionId = "11111111111111111111111111111104",
                fileSha256 = sha,
                lastAttemptAt = 0,
                activeCommitToken = string.Empty,
                activeCommitExpiresAtUtc = 0
            };
            Assert.AreEqual(ReceiptLookupState.DefinitelyNotReceived, ArtifactTransportPolicy.ParseV2ReceiptResponse(notFoundJson, idleItem, 5000).State);

            // Strict mode parity on legacy v1 receipts returned by receipt lookup (without v2-inflight-aware protocol).
            bool prevStrict = AnalyticsConfig.RequireFeedbackReceipt;
            try
            {
                AnalyticsConfig.RequireFeedbackReceipt = true;
                var strictItem = new ArtifactUploadItem
                {
                    submissionId = "11111111111111111111111111111106",
                    project = "POB",
                    fileSha256 = sha
                };
                string canonicalId = FeedbackUploadQueue.ComputeCanonicalReceiptId("POB", strictItem.submissionId);
                string nonCanonicalV1 = $"{{\"receipt_version\":1,\"status\":\"ok\",\"project\":\"POB\",\"submission_id\":\"{strictItem.submissionId}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"non-canonical\"}}";
                string wrongProjectV1 = $"{{\"receipt_version\":1,\"status\":\"ok\",\"project\":\"WRONG\",\"submission_id\":\"{strictItem.submissionId}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"{canonicalId}\"}}";
                string validCanonicalV1 = $"{{\"receipt_version\":1,\"status\":\"ok\",\"project\":\"POB\",\"submission_id\":\"{strictItem.submissionId}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"{canonicalId}\"}}";

                Assert.AreEqual(ReceiptLookupState.Indeterminate, ArtifactTransportPolicy.ParseV2ReceiptResponse(nonCanonicalV1, strictItem, 5000).State,
                    "Strict receipt lookup must reject non-canonical legacy v1 receipt_id.");
                Assert.AreEqual(ReceiptLookupState.Indeterminate, ArtifactTransportPolicy.ParseV2ReceiptResponse(wrongProjectV1, strictItem, 5000).State,
                    "Strict receipt lookup must reject mismatched project on legacy v1 receipt.");
                Assert.AreEqual(ReceiptLookupState.Confirmed, ArtifactTransportPolicy.ParseV2ReceiptResponse(validCanonicalV1, strictItem, 5000).State,
                    "Strict receipt lookup must accept matching project + canonical legacy v1 receipt_id.");
            }
            finally
            {
                AnalyticsConfig.RequireFeedbackReceipt = prevStrict;
            }
        }

        [Test]
        public void WindowsSlotQueueStore_CompactionRetainsTriggeringEnqueueAndUpdate_AndHealsTornTail()
        {
            long now = 1_765_000_000L;
            string storeDir = Path.Combine(_tempDir, "win_compact_store");
            var store = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            store.Initialize();

            string payloadFile = Path.Combine(_tempDir, "compact_payload.zip");
            File.WriteAllBytes(payloadFile, new byte[] { 80, 75, 5, 6, 9, 8, 7, 6 });

            var item1 = new ArtifactUploadItem
            {
                submissionId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa01",
                category = ArtifactCategories.Feedback,
                project = "POB",
                version = "1.0"
            };
            Assert.IsTrue(store.TryEnqueueFromFile(payloadFile, item1, out _, out _));

            // Pad active journal_a just under the 256 KiB compaction threshold so the NEXT enqueue triggers compaction.
            string journalA = Path.Combine(storeDir, "queue_journal_a.jsonl");
            long padBytes = ArtifactQueueStore.JournalCompactionThresholdBytes - new FileInfo(journalA).Length - 128;
            Assert.Greater(padBytes, 0);
            File.AppendAllText(journalA, new string('x', (int)padBytes) + "\n", Encoding.ASCII);

            var item2 = new ArtifactUploadItem
            {
                submissionId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa02",
                category = ArtifactCategories.Feedback,
                project = "POB",
                version = "1.0"
            };
            Assert.IsTrue(store.TryEnqueueFromFile(payloadFile, item2, out _, out _));
            Assert.AreEqual("1", File.ReadAllText(Path.Combine(storeDir, "journal_epoch.txt")).Trim());

            // Reload from disk: BOTH item1 and the compaction-triggering item2 MUST survive!
            var afterEnqueueReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterEnqueueReload.Initialize();
            Assert.AreEqual(2, afterEnqueueReload.Count);
            Assert.IsTrue(afterEnqueueReload.GetSnapshot().Any(i => i.submissionId == item2.submissionId));

            // Pad active journal_b just under 256 KiB so the NEXT TryUpdateItem triggers compaction (epoch 1 -> 2).
            string journalB = Path.Combine(storeDir, "queue_journal_b.jsonl");
            long padBytesB = ArtifactQueueStore.JournalCompactionThresholdBytes - new FileInfo(journalB).Length - 128;
            Assert.Greater(padBytesB, 0);
            File.AppendAllText(journalB, new string('y', (int)padBytesB) + "\n", Encoding.ASCII);

            ArtifactUploadItem toUpdate = afterEnqueueReload.GetSnapshot().Single(i => i.submissionId == item2.submissionId).Copy();
            toUpdate.activeCommitToken = "tok-must-survive-compaction";
            Assert.IsTrue(afterEnqueueReload.TryUpdateItem(toUpdate));
            Assert.AreEqual("2", File.ReadAllText(Path.Combine(storeDir, "journal_epoch.txt")).Trim());

            var afterUpdateReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterUpdateReload.Initialize();
            ArtifactUploadItem reloadedItem2 = afterUpdateReload.GetSnapshot().Single(i => i.submissionId == item2.submissionId);
            Assert.AreEqual("tok-must-survive-compaction", reloadedItem2.activeCommitToken);

            // Simulate a crash leaving a torn tail line WITHOUT trailing '\n' in active journal_a.
            File.AppendAllText(journalA, "deadbeef|{\"torn\":true", Encoding.ASCII);
            var afterTornReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterTornReload.Initialize();
            Assert.AreEqual(2, afterTornReload.Count);

            // First append after torn tail MUST heal newline separator so the new item survives the next reload.
            var item3 = new ArtifactUploadItem
            {
                submissionId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa03",
                category = ArtifactCategories.Feedback,
                project = "POB",
                version = "1.0"
            };
            Assert.IsTrue(afterTornReload.TryEnqueueFromFile(payloadFile, item3, out _, out _));

            var finalReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            finalReload.Initialize();
            Assert.AreEqual(3, finalReload.Count);
            Assert.IsTrue(finalReload.GetSnapshot().Any(i => i.submissionId == item3.submissionId));

            // Simulate torn tail without '\n' in tombstone_log.jsonl AND crash right before DELETE hits journal_a.
            string journalSnapshotBeforeDelete = File.ReadAllText(journalA, Encoding.UTF8);
            File.AppendAllText(Path.Combine(storeDir, "tombstone_log.jsonl"), "deadbeef|{\"torn_tomb\":true", Encoding.ASCII);
            Assert.IsTrue(finalReload.TryRemoveTerminal(ArtifactQueueStore.ItemIdentityKey(item3), "confirmed_after_torn_tomb"));
            // Restore journal_a to pre-DELETE state so ONLY the healed tombstone prevents resurrection.
            File.WriteAllText(journalA, journalSnapshotBeforeDelete, Encoding.UTF8);

            var afterTombReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterTombReload.Initialize();
            Assert.AreEqual(2, afterTombReload.Count);
            Assert.IsFalse(afterTombReload.GetSnapshot().Any(i => i.submissionId == item3.submissionId));
            // Independently prove tombstone survived torn tail: re-enqueueing item3 MUST fail with already_tombstoned.
            Assert.IsFalse(afterTombReload.TryEnqueueFromFile(payloadFile, item3, out string tombCode, out string tombReason));
            Assert.AreEqual(FeedbackFailureCodes.InvalidRequest, tombCode);
            Assert.AreEqual("already_tombstoned", tombReason);

            // Missing identity on non-legacy item MUST be rejected; legacyNoId auto-generates durable idempotencyKey.
            var missingIdItem = new ArtifactUploadItem { category = ArtifactCategories.Feedback, project = "POB", version = "1.0" };
            Assert.IsFalse(afterTombReload.TryEnqueueFromFile(payloadFile, missingIdItem, out string missCode, out string missReason));
            Assert.AreEqual(FeedbackFailureCodes.InvalidRequest, missCode);
            Assert.AreEqual("missing_identity", missReason);

            var legacyNoIdItem = new ArtifactUploadItem { category = ArtifactCategories.Feedback, project = "POB", version = "1.0", isLegacyNoId = true };
            Assert.IsTrue(afterTombReload.TryEnqueueFromFile(payloadFile, legacyNoIdItem, out _, out _));
            var afterLegacyReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterLegacyReload.Initialize();
            Assert.AreEqual(3, afterLegacyReload.Count, "Auto-assigned idempotencyKey must allow legacyNoId item to survive reload.");

            // Epoch publish failure injection (post-write Flush error):
            // New epoch byte "3\n" hits disk BEFORE Flush throws -> subsequent writes MUST fail closed while uncertain
            // (never falsely confirming a write to stale journal_a that reload from epoch 3 would miss),
            // and clearing the fault repairs epoch back to 2 first so subsequent writes survive compaction & reload!
            string journalASizePad = new string('z', (int)Math.Max(1, ArtifactQueueStore.JournalCompactionThresholdBytes - new FileInfo(journalA).Length + 128));
            File.AppendAllText(journalA, journalASizePad + "\n", Encoding.ASCII);
            bool failAfterEpochWrite = true;
            afterLegacyReload._afterEpochWriteBeforeFlushHook = _ =>
            {
                if (failAfterEpochWrite)
                    throw new IOException("simulated_post_write_epoch_flush_fail");
            };
            var item4 = new ArtifactUploadItem
            {
                submissionId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa04",
                category = ArtifactCategories.Feedback,
                project = "POB",
                version = "1.0"
            };
            // item4 was durably appended to journal_a AND compacted into journal_b before post-write Flush threw.
            Assert.IsTrue(afterLegacyReload.TryEnqueueFromFile(payloadFile, item4, out _, out _));
            Assert.AreEqual("3", File.ReadAllText(Path.Combine(storeDir, "journal_epoch.txt")).Trim());
            string standbySnapshot = File.ReadAllText(journalB, Encoding.UTF8);

            // While epoch publish remains uncertain and repair keeps failing, subsequent enqueue & update MUST return false
            // (refusing to confirm writes that reload from disk epoch 3 would lose, and never overwriting journal_b).
            var item5 = new ArtifactUploadItem
            {
                submissionId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa05",
                category = ArtifactCategories.Feedback,
                project = "POB",
                version = "1.0"
            };
            Assert.IsFalse(afterLegacyReload.TryEnqueueFromFile(payloadFile, item5, out string uncCode, out _));
            Assert.AreEqual(FeedbackFailureCodes.QueuePersistence, uncCode);
            ArtifactUploadItem upd4WhileUncertain = afterLegacyReload.GetSnapshot().Single(i => i.submissionId == item4.submissionId).Copy();
            upd4WhileUncertain.activeCommitToken = "tok-must-not-be-falsely-confirmed";
            Assert.IsFalse(afterLegacyReload.TryUpdateItem(upd4WhileUncertain));
            Assert.AreEqual(standbySnapshot, File.ReadAllText(journalB, Encoding.UTF8), "Uncertain epoch state must never overwrite standby journal.");

            // Reload from disk epoch 3 (journal_b) preserves ALL 4 confirmed items (zero confirmed-write loss!).
            var afterEpochFailReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterEpochFailReload.Initialize();
            Assert.AreEqual(4, afterEpochFailReload.Count);
            Assert.IsTrue(afterEpochFailReload.GetSnapshot().Any(i => i.submissionId == item4.submissionId));

            // Clear transient fault: next write first repairs epoch marker back to 2, appends item5, compacts to 3, and survives reload!
            failAfterEpochWrite = false;
            Assert.IsTrue(afterLegacyReload.TryEnqueueFromFile(payloadFile, item5, out _, out _));
            Assert.AreEqual("3", File.ReadAllText(Path.Combine(storeDir, "journal_epoch.txt")).Trim());
            ArtifactUploadItem upd5 = afterLegacyReload.GetSnapshot().Single(i => i.submissionId == item5.submissionId).Copy();
            upd5.activeCommitToken = "tok-after-epoch-recovery";
            Assert.IsTrue(afterLegacyReload.TryUpdateItem(upd5));
            var afterRecoveryReload = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            afterRecoveryReload.Initialize();
            Assert.AreEqual(5, afterRecoveryReload.Count);
            Assert.AreEqual("tok-after-epoch-recovery", afterRecoveryReload.GetSnapshot().Single(i => i.submissionId == item5.submissionId).activeCommitToken);
        }

        [Test]
        public void WindowsSlotQueueStore_ZeroNewDirEntries_TombstoneAbort_NoResurrection_AndDualPool()
        {
            long now = 1_765_000_000L;
            bool failTombstone = false;
            string storeDir = Path.Combine(_tempDir, "win_store");
            var store = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now,
                tombstoneFlushHook: _ => { if (failTombstone) throw new IOException("simulated_disk_full"); });

            store.Initialize();
            Assert.IsTrue(store.IsBootstrapBarrierVerified);
            Assert.IsTrue(File.Exists(Path.Combine(storeDir, "bootstrap_ready.flag")));

            string[] entriesAfterInit = Directory.GetFileSystemEntries(storeDir).OrderBy(x => x).ToArray();

            string payloadFile = Path.Combine(_tempDir, "payload.zip");
            File.WriteAllBytes(payloadFile, new byte[] { 80, 75, 5, 6, 1, 2, 3, 4 });

            var fbItem = new ArtifactUploadItem
            {
                submissionId = "11111111111111111111111111111111",
                category = ArtifactCategories.Feedback,
                project = "POB",
                version = "1.0"
            };
            Assert.IsTrue(store.TryEnqueueFromFile(payloadFile, fbItem, out _, out _));

            // Steady-state enqueue on Windows slot store creates ZERO new directory entries!
            string[] entriesAfterEnqueue = Directory.GetFileSystemEntries(storeDir).OrderBy(x => x).ToArray();
            CollectionAssert.AreEqual(entriesAfterInit, entriesAfterEnqueue);

            // Tombstone flush failure MUST hard-abort deletion without removing item!
            string key = ArtifactQueueStore.ItemIdentityKey(fbItem);
            failTombstone = true;
            Assert.IsFalse(store.TryRemoveTerminal(key, "test_delete"));
            Assert.AreEqual(1, store.Count);

            // Normal terminal delete succeeds and NEVER resurrects after reopen!
            failTombstone = false;
            Assert.IsTrue(store.TryRemoveTerminal(key, "server_confirmed"));
            Assert.AreEqual(0, store.Count);

            // Append a torn/corrupt tail line to active journal and verify clean recovery + zero resurrection
            File.AppendAllText(Path.Combine(storeDir, "queue_journal_a.jsonl"), "deadbeef|{\"truncated\":");
            var reopened = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            reopened.Initialize();
            Assert.AreEqual(0, reopened.Count);

            // Dual pool check: non-feedback limited to flexible pool (10 items), leaving 10 guaranteed for feedback!
            for (int i = 0; i < ArtifactQueueStore.FlexiblePoolItems; i++)
            {
                var d = new ArtifactUploadItem
                {
                    submissionId = $"dump_{i:D2}_0000000000000000",
                    category = ArtifactCategories.CrashDump,
                    project = "POB"
                };
                Assert.IsTrue(reopened.TryEnqueueFromFile(payloadFile, d, out _, out _));
            }
            var dumpOverflow = new ArtifactUploadItem
            {
                submissionId = "dump_overflow_00000000",
                category = ArtifactCategories.CrashDump,
                project = "POB"
            };
            Assert.IsFalse(reopened.TryEnqueueFromFile(payloadFile, dumpOverflow, out string fCode, out string fReason));
            Assert.AreEqual(FeedbackFailureCodes.QueueFull, fCode);
            Assert.AreEqual("flexible_item_quota_exceeded", fReason);

            // Feedback CAN still enqueue into its guaranteed pool!
            var guaranteedFb = new ArtifactUploadItem
            {
                submissionId = "22222222222222222222222222222222",
                category = ArtifactCategories.Feedback,
                project = "POB"
            };
            Assert.IsTrue(reopened.TryEnqueueFromFile(payloadFile, guaranteedFb, out _, out _));

            // Advance clock past 7d crash_dump local retention -> crash dumps purged on startup while feedback kept!
            now += ArtifactTransportPolicy.CrashDumpLocalRetentionSeconds + 60;
            var after7d = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            after7d.Initialize();
            Assert.AreEqual(1, after7d.Count);
            Assert.AreEqual(ArtifactCategories.Feedback, after7d.GetSnapshot()[0].category);
        }

        [Test]
        public void PosixQueueStore_PersistsAtomically_AndUnlocksLegacyTransientTlsLock()
        {
            string storeDir = Path.Combine(_tempDir, "posix_store");
            var store = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: false,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
            store.Initialize();

            string payloadFile = Path.Combine(_tempDir, "p.zip");
            File.WriteAllBytes(payloadFile, new byte[] { 1, 2, 3, 4, 5 });
            var item = new ArtifactUploadItem
            {
                submissionId = "33333333333333333333333333333333",
                category = ArtifactCategories.Feedback,
                project = "POB",
                blocked = true,
                blockedUntil = 9999999999L,
                lastFailureCode = FeedbackFailureCodes.Certificate,
                lastFailureReason = "tls_handshake_failed",
                deliveryState = FeedbackDeliveryState.NeedsAction
            };
            Assert.IsTrue(store.TryEnqueueFromFile(payloadFile, item, out _, out _));

            var reopened = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: false,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
            reopened.Initialize();
            Assert.AreEqual(1, reopened.Count);
            ArtifactUploadItem loaded = reopened.GetSnapshot()[0];
            Assert.IsFalse(loaded.blocked);
            Assert.AreEqual(0, loaded.blockedUntil);
            Assert.AreEqual(FeedbackFailureCodes.TransientTlsHandshake, loaded.lastFailureCode);
            Assert.AreEqual(FeedbackDeliveryState.Retrying, loaded.deliveryState);
        }

        [Test]
        public void DecoupledCrashDumpEnqueue_PreservesParentFeedbackAndSets7DayRetention()
        {
            long now = 1_765_000_000L;
            string storeDir = Path.Combine(_tempDir, "decoupled_store");
            var store = new ArtifactQueueStore(
                storeDir,
                forceWindowsSlotMode: true,
                freeDiskBytesProvider: _ => 1024L * 1024 * 1024,
                utcNowSecondsProvider: () => now);
            store.Initialize();

            string fbZip = Path.Combine(_tempDir, "fb.zip");
            string dumpFile = Path.Combine(_tempDir, "crash.dmp");
            File.WriteAllBytes(fbZip, new byte[] { 80, 75, 5, 6, 9, 8, 7, 6 });
            File.WriteAllBytes(dumpFile, new byte[] { 77, 68, 77, 80, 0, 1, 2, 3 });

            // 1. Parent feedback enqueues independently first
            var parent = new ArtifactUploadItem
            {
                submissionId = "44444444444444444444444444444444",
                category = ArtifactCategories.Feedback,
                project = "POB"
            };
            Assert.IsTrue(store.TryEnqueueFromFile(fbZip, parent, out _, out _));
            string parentSha = store.GetSnapshot()[0].fileSha256;

            // 2. Best-effort decoupled crash_dump enqueues with parent linkage & 7d local retention
            int count = ArtifactUploadService.TryEnqueueDecoupledCrashDumps(
                store, parent.submissionId, parentSha, "POB", "1.0", new[] { dumpFile });
            Assert.AreEqual(1, count);
            Assert.AreEqual(2, store.Count);

            ArtifactUploadItem child = store.GetSnapshot().First(i => i.category == ArtifactCategories.CrashDump);
            Assert.AreEqual(parent.submissionId, child.parentSubmissionId);
            Assert.AreEqual(parentSha, child.parentOriginalSha256);
            Assert.AreEqual(now + ArtifactTransportPolicy.CrashDumpLocalRetentionSeconds, child.localMaxRetentionUtc);
        }

        [Test]
        public void LegacyTlsUnlock_UnlocksTransientF203ButKeepsStrictCertF203Blocked()
        {
            var transient = new ArtifactUploadItem
            {
                blocked = true,
                blockedUntil = 999999L,
                lastFailureCode = FeedbackFailureCodes.Certificate,
                lastFailureReason = "certificate_tls",
                deliveryState = FeedbackDeliveryState.NeedsAction
            };
            Assert.IsTrue(ArtifactQueueStore.UnlockLegacyTransientTlsLock(transient));
            Assert.IsFalse(transient.blocked);
            Assert.AreEqual(FeedbackFailureCodes.TransientTlsHandshake, transient.lastFailureCode);

            var strictCert = new ArtifactUploadItem
            {
                blocked = true,
                blockedUntil = 999999L,
                lastFailureCode = FeedbackFailureCodes.Certificate,
                lastFailureReason = "certificate_trust_failed",
                deliveryState = FeedbackDeliveryState.NeedsAction
            };
            Assert.IsFalse(ArtifactQueueStore.UnlockLegacyTransientTlsLock(strictCert));
            Assert.IsTrue(strictCert.blocked);
            Assert.AreEqual(FeedbackFailureCodes.Certificate, strictCert.lastFailureCode);
        }

        [Test]
        public void MultipartUploadFileBuilder_StreamsPayloadAndCleansOnlyTempEnvelope()
        {
            string sourcePath = Path.Combine(_tempDir, "feedback_stream.zip");
            byte[] payload = new byte[200 * 1024]; // > 3x 64 KiB chunk buffer
            for (int i = 0; i < payload.Length; i++)
                payload[i] = (byte)((i * 31 + 7) & 0xFF);
            File.WriteAllBytes(sourcePath, payload);

            string tempPath;
            using (var prepared = MultipartUploadFileBuilder.CreateFromFile(
                sourcePath,
                "file",
                "my\"evil\r\n.zip",
                "application/zip",
                new[]
                {
                    new KeyValuePair<string, string>("version", "POB_1.0"),
                    new KeyValuePair<string, string>("submission_id", "sub1234567890")
                },
                tempDirectory: _tempDir))
            {
                tempPath = prepared.TempFilePath;
                Assert.IsTrue(File.Exists(tempPath));
                Assert.AreNotEqual(sourcePath, tempPath);
                StringAssert.StartsWith("multipart/form-data; boundary=", prepared.ContentTypeHeader);

                byte[] wire = File.ReadAllBytes(tempPath);
                Assert.AreEqual(prepared.ContentLength, wire.LongLength);
                string headerText = Encoding.UTF8.GetString(wire, 0, Math.Min(wire.Length, 1024));
                StringAssert.Contains("name=\"version\"\r\n\r\nPOB_1.0\r\n", headerText);
                StringAssert.Contains("name=\"submission_id\"\r\n\r\nsub1234567890\r\n", headerText);
                StringAssert.Contains("filename=\"my_evil__.zip\"", headerText);
                StringAssert.Contains("Content-Type: application/zip\r\n\r\n", headerText);

                string trailerText = Encoding.ASCII.GetString(wire, wire.Length - 128, 128);
                StringAssert.EndsWith("\r\n--" + prepared.Boundary + "--\r\n", trailerText);

                // Verify exact payload bytes appear intact inside the multipart body.
                int markerIdx = FindSubsequence(wire, payload, 0, 1024);
                Assert.Greater(markerIdx, 0, "Expected exact binary payload inside multipart file.");
            }

            Assert.IsFalse(File.Exists(tempPath), "Temp multipart file must be removed on Dispose.");
            Assert.IsTrue(File.Exists(sourcePath), "Source payload file must NEVER be deleted.");
        }

        [UnityTest]
        public IEnumerator FeedbackUploadQueue_RealV2Flow_PresignPutCommit_AndFallbackAndRecovery()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevAppId = AnalyticsConfig.AppId;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            bool prevV2 = AnalyticsConfig.EnableDirectUploadV2;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;
            string queueKey = "zgs_v2_e2e_" + Guid.NewGuid().ToString("N");

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var observedPaths = new List<string>();
            byte[] receivedPutBytes = null;

            string zipPath = Path.Combine(_tempDir, "e2e_v2.zip");
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06-synthetic-cos-v2-payload-bytes-" + new string('Z', 4096));
            File.WriteAllBytes(zipPath, zipBytes);
            string zipSha256 = ComputeSha256Hex(zipBytes);
            const string subId = "11111111111111111111111111111122";
            string putPath = $"/staging/prod/feedback/TEST/{subId}/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.bin";

            Task server = Task.Run(() =>
            {
                // Expect 3 HTTP requests: POST /upload/v2/presign -> PUT staging -> POST /upload/v2/commit
                for (int i = 0; i < 3; i++)
                {
                    var req = ReadSingleHttpRequest(listener);
                    lock (observedPaths) observedPaths.Add(req.Method + " " + req.Path);
                    if (req.Method == "POST" && req.Path == "/upload/v2/presign")
                    {
                        string putUrl = $"http://127.0.0.1:{port}{putPath}?q-sign-algorithm=sha1&q-header-list=content-length;content-md5;content-type;host&q-signature={new string('a', 40)}";
                        string body = $"{{\"state\":\"presigned\",\"attempt_id\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"put_url\":\"{putUrl}\",\"commit_token\":\"tok-v2-1\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}";
                        WriteHttpResponse(req.Stream, "200 OK", body);
                    }
                    else if (req.Method == "PUT" && req.Path.StartsWith(putPath, StringComparison.Ordinal))
                    {
                        receivedPutBytes = req.Body;
                        WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                    }
                    else if (req.Method == "POST" && req.Path == "/upload/v2/commit")
                    {
                        string body = $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"submission_id\":\"{subId}\",\"original_sha256\":\"{zipSha256}\",\"receipt_id\":\"rcpt-v2-ok\",\"partial\":false}}";
                        WriteHttpResponse(req.Stream, "200 OK", body);
                    }
                    else
                    {
                        WriteHttpResponse(req.Stream, "404 Not Found", "{\"detail\":\"unexpected\"}");
                    }
                    req.Close();
                }
            });

            try
            {
                SetQueueStaticField("_queueKeyOverride", queueKey);
                SetQueueStaticField("_isProcessing", false);
                SetQueueStaticField("_pendingUploads", null);
                SetQueueStaticField("_tryUploadOverride", null);
                SetQueueStaticField("_tryUploadDetailedOverride", null);
                SetQueueStaticField("_persistQueueOverride", null);
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                FeedbackUploadQueue.Initialize();
                SetQueueStaticField("_backgroundRunning", true);

                AnalyticsConfig.ServerUrl = "http://127.0.0.1:" + port;
                AnalyticsConfig.UploadSecret = "synthetic-v2-secret";
                AnalyticsConfig.AppId = "TEST";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-uploads-1250000000";
                AnalyticsConfig.EnableDirectUploadV2 = true;
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (url, _) => url.StartsWith("http://127.0.0.1:" + port + putPath, StringComparison.Ordinal);

                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subId, zipPath, "TEST_1.0", "Tester"));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());

                Assert.IsTrue(server.Wait(3000), "Synthetic v2 server did not complete.");
                CollectionAssert.AreEqual(
                    new[] { "POST /upload/v2/presign", "PUT " + putPath, "POST /upload/v2/commit" },
                    observedPaths.Select(p => p.Split('?')[0]).ToArray());
                CollectionAssert.AreEqual(zipBytes, receivedPutBytes, "COS PUT must stream exact file bytes via UploadHandlerFile.");
                Assert.AreEqual(0, FeedbackUploadQueue.PendingCount);
                Assert.IsFalse(File.Exists(zipPath));
            }
            finally
            {
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                FeedbackUploadQueue.ClearQueue();
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                SetQueueStaticField("_queueKeyOverride", null);
                SetQueueStaticField("_backgroundRunning", false);
                SetQueueStaticField("_pendingUploads", null);
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.AppId = prevAppId;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.EnableDirectUploadV2 = prevV2;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator ArtifactUploadV2_FallbackOn503Disabled_NoFallbackOnCircuitOpen_AndResumedCommitPreservesTicket()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var paths = new List<string>();
            string zipPath = Path.Combine(_tempDir, "fallback_v2.zip");
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06-fallback-streaming-multipart");
            File.WriteAllBytes(zipPath, zipBytes);
            string sha = ComputeSha256Hex(zipBytes);
            string md5 = ComputeMd5Base64(zipBytes);
            const string sub1 = "22222222222222222222222222222201";
            const string sub2 = "22222222222222222222222222222202";
            const string sub3 = "22222222222222222222222222222203";

            Task server = Task.Run(() =>
            {
                // Case 1: presign 503 direct_upload_disabled -> streaming multipart POST /upload 200
                // Case 2: presign 503 upload_budget_circuit_open -> NO fallback!
                // Case 3: cross-restart item with prior activeBootSessionId -> receipt indeterminate -> commit 503 -> ticket PRESERVED!
                for (int i = 0; i < 5; i++)
                {
                    var req = ReadSingleHttpRequest(listener);
                    lock (paths) paths.Add(req.Method + " " + req.Path);
                    if (i == 0 && req.Path == "/upload/v2/presign")
                        WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"direct_upload_disabled\"}");
                    else if (i == 1 && req.Path == "/upload")
                        WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"status\":\"ok\",\"submission_id\":\"{sub1}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt-fallback-1\"}}");
                    else if (i == 2 && req.Path == "/upload/v2/presign")
                        WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"upload_budget_circuit_open\"}");
                    else if (i == 3 && req.Path == "/upload/v2/receipt")
                        WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"temp_unavailable\"}");
                    else if (i == 4 && req.Path == "/upload/v2/commit")
                        WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"transient_backend\"}");
                    else
                        WriteHttpResponse(req.Stream, "500 Internal Server Error", "{}");
                    req.Close();
                }
            });

            try
            {
                AnalyticsConfig.ServerUrl = "http://127.0.0.1:" + port;
                AnalyticsConfig.UploadSecret = "synthetic-v2-secret";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-uploads-1250000000";
                AnalyticsConfig.ArtifactUploadDomain = "prod";

                // 1) 503 direct_upload_disabled falls back to streaming multipart POST /upload
                var item1 = new ArtifactUploadItem
                {
                    submissionId = sub1,
                    idempotencyKey = sub1,
                    category = ArtifactCategories.Feedback,
                    project = "TEST",
                    payloadPath = zipPath,
                    version = "TEST_1.0",
                    fileSize = zipBytes.Length,
                    fileSha256 = sha,
                    contentMd5Base64 = md5,
                    contentType = "application/zip"
                };
                ArtifactUploadService.AttemptOutcome out1 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt((ArtifactQueueStore)null, item1, r => out1 = r));
                Assert.IsTrue(out1.Succeeded, "Expected controlled v2->v1 fallback to succeed: " + out1.Reason);
                Assert.IsTrue(File.Exists(zipPath), "Fallback must never delete source payload file.");

                // 2) 503 upload_budget_circuit_open MUST NOT fall back to /upload
                var item2 = new ArtifactUploadItem
                {
                    submissionId = sub2,
                    idempotencyKey = sub2,
                    category = ArtifactCategories.Feedback,
                    project = "TEST",
                    payloadPath = zipPath,
                    version = "TEST_1.0",
                    fileSize = zipBytes.Length,
                    fileSha256 = sha,
                    contentMd5Base64 = md5,
                    contentType = "application/zip"
                };
                ArtifactUploadService.AttemptOutcome out2 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt((ArtifactQueueStore)null, item2, r => out2 = r));
                Assert.IsFalse(out2.Succeeded);
                Assert.AreEqual("upload_budget_circuit_open", out2.Reason);

                // 3) Cross-restart resumed commit hitting transient 503 MUST preserve activeCommitToken!
                var item3 = new ArtifactUploadItem
                {
                    submissionId = sub3,
                    idempotencyKey = sub3,
                    category = ArtifactCategories.Feedback,
                    project = "TEST",
                    payloadPath = zipPath,
                    version = "TEST_1.0",
                    fileSize = zipBytes.Length,
                    fileSha256 = sha,
                    contentMd5Base64 = md5,
                    contentType = "application/zip",
                    activeAttemptId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                    activeCommitToken = "persisted-prior-boot-token",
                    activeBootSessionId = "prior-boot-session-id"
                };
                ArtifactUploadService.AttemptOutcome out3 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt((ArtifactQueueStore)null, item3, r => out3 = r));
                Assert.IsFalse(out3.Succeeded);
                Assert.IsFalse(out3.ShouldRetryFromPresign);
                Assert.AreEqual("persisted-prior-boot-token", item3.activeCommitToken, "Transient commit error must NOT clear active commit token.");

                Assert.IsTrue(server.Wait(3000), "Synthetic server did not finish all 5 requests.");
                CollectionAssert.AreEqual(
                    new[]
                    {
                        "POST /upload/v2/presign",
                        "POST /upload",
                        "POST /upload/v2/presign",
                        "GET /upload/v2/receipt",
                        "POST /upload/v2/commit"
                    },
                    paths);
            }
            finally
            {
                listener.Stop();
                try { server.Wait(1000); } catch { }
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator ArtifactUploadV2_PersistFailureBeforePut_AbortsWithoutIssuingPut()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            int requestCount = 0;
            string zipPath = Path.Combine(_tempDir, "abort_before_put.zip");
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06-abort-before-put");
            File.WriteAllBytes(zipPath, zipBytes);
            const string subId = "33333333333333333333333333333301";
            string putPath = $"/staging/prod/feedback/TEST/{subId}/cccccccccccccccccccccccccccccccc.bin";

            Task server = Task.Run(() =>
            {
                var req = ReadSingleHttpRequest(listener);
                requestCount++;
                string putUrl = $"http://127.0.0.1:{port}{putPath}";
                string body = $"{{\"state\":\"presigned\",\"attempt_id\":\"cccccccccccccccccccccccccccccccc\",\"put_url\":\"{putUrl}\",\"commit_token\":\"tok-abort\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}";
                WriteHttpResponse(req.Stream, "200 OK", body);
                req.Close();
            });

            try
            {
                AnalyticsConfig.ServerUrl = "http://127.0.0.1:" + port;
                AnalyticsConfig.UploadSecret = "synthetic-v2-secret";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-uploads-1250000000";
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (_, _) => true;

                var item = new ArtifactUploadItem
                {
                    submissionId = subId,
                    idempotencyKey = subId,
                    category = ArtifactCategories.Feedback,
                    project = "TEST",
                    payloadPath = zipPath,
                    version = "TEST_1.0",
                    fileSize = zipBytes.Length,
                    fileSha256 = ComputeSha256Hex(zipBytes),
                    contentMd5Base64 = ComputeMd5Base64(zipBytes),
                    contentType = "application/zip"
                };

                ArtifactUploadService.AttemptOutcome outcome = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(item, _ => false, r => outcome = r));
                Assert.IsFalse(outcome.Succeeded);
                Assert.AreEqual("ticket_persist_failed", outcome.Reason);
                Assert.IsTrue(server.Wait(2000));
                Assert.AreEqual(1, requestCount, "PUT must NEVER be issued when ticket persistence fails.");
            }
            finally
            {
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator FeedbackUploadQueue_SameProcessCommitTimeout_ResumesCommitWithoutDuplicatePresignOr429()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevAppId = AnalyticsConfig.AppId;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            bool prevV2 = AnalyticsConfig.EnableDirectUploadV2;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;
            string queueKey = "zgs_v2_sameproc_" + Guid.NewGuid().ToString("N");

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            int presignCount = 0;
            int putCount = 0;
            int receiptCount = 0;
            int commitCount = 0;
            bool saw429 = false;
            var commitBodies = new List<string>();

            string zipPath = Path.Combine(_tempDir, "same_proc_commit_retry.zip");
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06-same-process-commit-retry-" + new string('R', 1024));
            File.WriteAllBytes(zipPath, zipBytes);
            string zipSha256 = ComputeSha256Hex(zipBytes);
            const string subId = "44444444444444444444444444444401";
            string putPath = $"/staging/prod/feedback/TEST/{subId}/dddddddddddddddddddddddddddddddd.bin";

            // Attempt 1: presign (200) -> PUT (200) -> commit (abrupt TCP disconnect before response!)
            // Attempts 2..4 (same process!): receipt (not_found) -> commit (503, abrupt disconnect, 200)
            // Total expected HTTP requests = 3 + 2 + 2 + 2 = 9. Never re-presigns or re-PUTs!
            Task server = Task.Run(() =>
            {
                for (int i = 0; i < 9; i++)
                {
                    var req = ReadSingleHttpRequest(listener);
                    if (req.Method == "POST" && req.Path == "/upload/v2/presign")
                    {
                        presignCount++;
                        if (presignCount > 3)
                        {
                            saw429 = true;
                            WriteHttpResponse(req.Stream, "429 Too Many Requests", "{\"detail\":\"too_many_active_attempts\"}");
                        }
                        else
                        {
                            string putUrl = $"http://127.0.0.1:{port}{putPath}?q-sign-algorithm=sha1&q-header-list=content-length;content-md5;content-type;host&q-signature={new string('d', 40)}";
                            string body = $"{{\"state\":\"presigned\",\"attempt_id\":\"dddddddddddddddddddddddddddddddd\",\"put_url\":\"{putUrl}\",\"commit_token\":\"tok-same-proc-1\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}";
                            WriteHttpResponse(req.Stream, "200 OK", body);
                        }
                    }
                    else if (req.Method == "PUT" && req.Path.StartsWith(putPath, StringComparison.Ordinal))
                    {
                        putCount++;
                        WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                    }
                    else if (req.Method == "GET" && req.Path == "/upload/v2/receipt")
                    {
                        receiptCount++;
                        WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}");
                    }
                    else if (req.Method == "POST" && req.Path == "/upload/v2/commit")
                    {
                        commitCount++;
                        lock (commitBodies) commitBodies.Add(Encoding.UTF8.GetString(req.Body ?? Array.Empty<byte>()));
                        if (commitCount == 1 || commitCount == 3)
                        {
                            // Real abrupt TCP disconnect simulating lost commit response / network drop
                            req.Close();
                            continue;
                        }
                        if (commitCount == 2)
                        {
                            WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"commit_timeout_simulated\"}");
                        }
                        else
                        {
                            string body = $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"submission_id\":\"{subId}\",\"original_sha256\":\"{zipSha256}\",\"receipt_id\":\"rcpt-same-proc-ok\",\"partial\":false}}";
                            WriteHttpResponse(req.Stream, "200 OK", body);
                        }
                    }
                    else
                    {
                        WriteHttpResponse(req.Stream, "404 Not Found", "{\"detail\":\"unexpected\"}");
                    }
                    req.Close();
                }
            });

            try
            {
                SetQueueStaticField("_queueKeyOverride", queueKey);
                SetQueueStaticField("_isProcessing", false);
                SetQueueStaticField("_pendingUploads", null);
                SetQueueStaticField("_tryUploadOverride", null);
                SetQueueStaticField("_tryUploadDetailedOverride", null);
                SetQueueStaticField("_persistQueueOverride", null);
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                FeedbackUploadQueue.Initialize();
                SetQueueStaticField("_backgroundRunning", true);

                AnalyticsConfig.ServerUrl = "http://127.0.0.1:" + port;
                AnalyticsConfig.UploadSecret = "synthetic-v2-secret";
                AnalyticsConfig.AppId = "TEST";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-uploads-1250000000";
                AnalyticsConfig.EnableDirectUploadV2 = true;
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (url, _) => url.StartsWith("http://127.0.0.1:" + port + putPath, StringComparison.Ordinal);

                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subId, zipPath, "TEST_1.0", "Tester"));

                for (int round = 0; round < 4; round++)
                {
                    yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                }

                Assert.IsTrue(server.Wait(3000), "Synthetic v2 server did not complete all 9 requests.");
                Assert.IsFalse(saw429, "Same-process commit retries must never trigger 429 too_many_active_attempts.");
                Assert.AreEqual(1, presignCount, "Must presign only once across same-process commit retries.");
                Assert.AreEqual(1, putCount, "Must PUT payload only once across same-process commit retries.");
                Assert.AreEqual(3, receiptCount, "Each resumed attempt must query receipt exactly once.");
                Assert.AreEqual(4, commitCount, "All 4 attempts must reuse commit_token without re-uploading.");
                foreach (string commitBody in commitBodies)
                    StringAssert.Contains("\"commit_token\":\"tok-same-proc-1\"", commitBody);
                Assert.AreEqual(0, FeedbackUploadQueue.PendingCount);
                Assert.IsFalse(File.Exists(zipPath));
            }
            finally
            {
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                FeedbackUploadQueue.ClearQueue();
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                SetQueueStaticField("_queueKeyOverride", null);
                SetQueueStaticField("_backgroundRunning", false);
                SetQueueStaticField("_pendingUploads", null);
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.AppId = prevAppId;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.EnableDirectUploadV2 = prevV2;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator ArtifactUploadV2_SameProcess_MissingZipConfirmsReceipt_Put408And429KeepTicket_Put403Retries_401AndClearPersistFailSafe()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevAppId = AnalyticsConfig.AppId;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            bool prevV2 = AnalyticsConfig.EnableDirectUploadV2;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;
            string queueKey = "zgs_v2_astra_edges_" + Guid.NewGuid().ToString("N");

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var paths = new List<string>();
            string zipPath = Path.Combine(_tempDir, "same_proc_edge_cases.zip");
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06-same-process-edge-cases");
            File.WriteAllBytes(zipPath, zipBytes);
            string sha = ComputeSha256Hex(zipBytes);
            string md5 = ComputeMd5Base64(zipBytes);

            string missingZipPath = Path.Combine(_tempDir, "deleted_after_commit.zip");
            File.WriteAllBytes(missingZipPath, zipBytes);

            const string subMissingZip = "55555555555555555555555555555501";
            const string subPut408And429 = "55555555555555555555555555555502";
            const string subPut403Queue = "55555555555555555555555555555503";
            const string sub401Expired = "55555555555555555555555555555504";
            const string subClearFail = "55555555555555555555555555555505";

            string putPath408 = $"/staging/prod/feedback/TEST/{subPut408And429}/11111111111111111111111111111111.bin";
            string putPath403a = $"/staging/prod/feedback/TEST/{subPut403Queue}/22222222222222222222222222222221.bin";
            string putPath403b = $"/staging/prod/feedback/TEST/{subPut403Queue}/22222222222222222222222222222222.bin";
            string putPath401 = $"/staging/prod/feedback/TEST/{sub401Expired}/33333333333333333333333333333333.bin";

            // Case 1 (4 reqs): Queue item presign -> PUT -> commit disconnect; local ZIP deleted; next ProcessPendingUploads confirms via receipt!
            // Case 2 (4 reqs): PUT 408 keeps activeCommitToken; PUT 429 keeps activeCommitToken.
            // Case 3 (6 reqs): Queue item presign -> PUT 403 -> clears ticket & queue stays Retrying (NOT Failed!)
            //                  -> next round outer receipt (not_found) -> fresh presign -> PUT -> commit 200!
            // Case 4 (5 reqs): Same-process active token -> receipt not_found -> commit 401 commit_token_expired -> clears ticket -> presign -> PUT -> commit 200!
            // Case 5 (2 reqs): Same-process active token -> receipt not_found -> commit 409 staging_object_missing -> persistItem returns false -> ticket restored, NO presign issued!
            // Total = 4 + 4 + 6 + 5 + 2 = 21 requests.
            Task server = Task.Run(() =>
            {
                for (int i = 0; i < 21; i++)
                {
                    var req = ReadSingleHttpRequest(listener);
                    lock (paths) paths.Add(req.Method + " " + req.Path.Split('?')[0]);
                    switch (i)
                    {
                        // Case 1: missing ZIP confirmed via receipt
                        case 0:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"put_url\":\"http://127.0.0.1:{port}/staging/prod/feedback/TEST/{subMissingZip}/a.bin\",\"commit_token\":\"tok-missing-zip\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 1:
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            break;
                        case 2:
                            req.Close();
                            continue;
                        case 3:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"lookup_state\":\"confirmed\",\"submission_id\":\"{subMissingZip}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt-missing-zip-ok\"}}");
                            break;
                        // Case 2a: PUT 408
                        case 4:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"11111111111111111111111111111111\",\"put_url\":\"http://127.0.0.1:{port}{putPath408}\",\"commit_token\":\"tok-put-408\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 5:
                            WriteHttpResponse(req.Stream, "408 Request Timeout", "<Error><Code>RequestTimeout</Code></Error>");
                            break;
                        // Case 2b: PUT 429
                        case 6:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"11111111111111111111111111111112\",\"put_url\":\"http://127.0.0.1:{port}{putPath408}\",\"commit_token\":\"tok-put-429\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 7:
                            WriteHttpResponse(req.Stream, "429 Too Many Requests", "<Error><Code>SlowDown</Code></Error>");
                            break;
                        // Case 3: Queue PUT 403 -> clears ticket & retries cleanly on next round
                        case 8:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"22222222222222222222222222222221\",\"put_url\":\"http://127.0.0.1:{port}{putPath403a}\",\"commit_token\":\"tok-put-403-old\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 9:
                            WriteHttpResponse(req.Stream, "403 Forbidden", "<Error><Code>AccessDenied</Code></Error>");
                            break;
                        case 10:
                            WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}");
                            break;
                        case 11:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"22222222222222222222222222222222\",\"put_url\":\"http://127.0.0.1:{port}{putPath403b}\",\"commit_token\":\"tok-put-403-new\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 12:
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            break;
                        case 13:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"submission_id\":\"{subPut403Queue}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt-403-recovered\"}}");
                            break;
                        // Case 4: 401 commit_token_expired clears ticket & re-presigns cleanly
                        case 14:
                            WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}");
                            break;
                        case 15:
                            WriteHttpResponse(req.Stream, "401 Unauthorized", "{\"detail\":\"commit_token_expired\"}");
                            break;
                        case 16:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"33333333333333333333333333333333\",\"put_url\":\"http://127.0.0.1:{port}{putPath401}\",\"commit_token\":\"tok-401-fresh\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 17:
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            break;
                        case 18:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"submission_id\":\"{sub401Expired}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt-401-fresh\"}}");
                            break;
                        // Case 5: ClearActiveTicket persist failure restores in-memory ticket & aborts before presign
                        case 19:
                            WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}");
                            break;
                        case 20:
                            WriteHttpResponse(req.Stream, "409 Conflict", "{\"detail\":\"staging_object_missing\"}");
                            break;
                        default:
                            WriteHttpResponse(req.Stream, "500 Internal Server Error", "{}");
                            break;
                    }
                    req.Close();
                }
            });

            try
            {
                SetQueueStaticField("_queueKeyOverride", queueKey);
                SetQueueStaticField("_isProcessing", false);
                SetQueueStaticField("_pendingUploads", null);
                SetQueueStaticField("_tryUploadOverride", null);
                SetQueueStaticField("_tryUploadDetailedOverride", null);
                SetQueueStaticField("_persistQueueOverride", null);
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                FeedbackUploadQueue.Initialize();
                SetQueueStaticField("_backgroundRunning", true);

                AnalyticsConfig.ServerUrl = "http://127.0.0.1:" + port;
                AnalyticsConfig.UploadSecret = "synthetic-v2-secret";
                AnalyticsConfig.AppId = "TEST";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-uploads-1250000000";
                AnalyticsConfig.EnableDirectUploadV2 = true;
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (_, _) => true;

                // 1) Queue commit disconnect -> delete local ZIP -> next same-process ProcessPendingUploads STILL confirms via receipt!
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subMissingZip, missingZipPath, "TEST_1.0", "Tester"));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(1, FeedbackUploadQueue.PendingCount);
                File.Delete(missingZipPath);
                Assert.IsFalse(File.Exists(missingZipPath));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(0, FeedbackUploadQueue.PendingCount, "Missing local ZIP must still confirm via server receipt when activeCommitToken exists.");

                // 2) PUT 408 and PUT 429 MUST preserve activeCommitToken (transient, never burn extra presign quota).
                var item408 = new ArtifactUploadItem
                {
                    submissionId = subPut408And429, idempotencyKey = subPut408And429,
                    category = ArtifactCategories.Feedback, project = "TEST", payloadPath = zipPath,
                    version = "TEST_1.0", fileSize = zipBytes.Length, fileSha256 = sha, contentMd5Base64 = md5, contentType = "application/zip"
                };
                ArtifactUploadService.AttemptOutcome out408 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(item408, _ => true, r => out408 = r));
                Assert.IsFalse(out408.Succeeded);
                Assert.AreEqual(408, out408.HttpStatusCode);
                Assert.AreEqual("tok-put-408", item408.activeCommitToken, "PUT 408 must preserve activeCommitToken.");

                var item429 = new ArtifactUploadItem
                {
                    submissionId = subPut408And429, idempotencyKey = subPut408And429,
                    category = ArtifactCategories.Feedback, project = "TEST", payloadPath = zipPath,
                    version = "TEST_1.0", fileSize = zipBytes.Length, fileSha256 = sha, contentMd5Base64 = md5, contentType = "application/zip"
                };
                ArtifactUploadService.AttemptOutcome out429 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(item429, _ => true, r => out429 = r));
                Assert.IsFalse(out429.Succeeded);
                Assert.AreEqual(429, out429.HttpStatusCode);
                Assert.AreEqual("tok-put-429", item429.activeCommitToken, "PUT 429 must preserve activeCommitToken.");

                // 3) Queue PUT 403 clears activeCommitToken, marks Retrying (NOT Failed!), and re-presigns cleanly on next round.
                string zip403 = Path.Combine(_tempDir, "put_403_retry.zip");
                File.WriteAllBytes(zip403, zipBytes);
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subPut403Queue, zip403, "TEST_1.0", "Tester"));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(1, FeedbackUploadQueue.PendingCount);
                var statusAfter403 = FeedbackUploadQueue.GetRecentSubmissions().First(s => s.SubmissionId == subPut403Queue);
                Assert.AreEqual(FeedbackDeliveryState.Retrying, statusAfter403.State, "COS PUT 403 must remain Retrying so next round can re-presign.");
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(0, FeedbackUploadQueue.PendingCount, "Second round after PUT 403 must re-presign and succeed.");

                // 4) Same-process 401 commit_token_expired clears ticket and re-presigns cleanly.
                var item401 = new ArtifactUploadItem
                {
                    submissionId = sub401Expired, idempotencyKey = sub401Expired,
                    category = ArtifactCategories.Feedback, project = "TEST", payloadPath = zipPath,
                    version = "TEST_1.0", fileSize = zipBytes.Length, fileSha256 = sha, contentMd5Base64 = md5, contentType = "application/zip",
                    activeAttemptId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", activeCommitToken = "tok-expired-401",
                    activeBootSessionId = ArtifactUploadService.CurrentBootSessionId
                };
                ArtifactUploadService.AttemptOutcome out401 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(item401, _ => true, r => out401 = r));
                Assert.IsTrue(out401.Succeeded, out401.Reason);
                Assert.AreEqual("tok-401-fresh", item401.activeCommitToken);

                // 5) Ticket clear persistence failure restores all 5 in-memory ticket fields, reports QueuePersistence
                //    with HTTP 0 (never permanent Failed), and NEVER re-presigns!
                var itemClearFail = new ArtifactUploadItem
                {
                    submissionId = subClearFail, idempotencyKey = subClearFail,
                    category = ArtifactCategories.Feedback, project = "TEST", payloadPath = zipPath,
                    version = "TEST_1.0", fileSize = zipBytes.Length, fileSha256 = sha, contentMd5Base64 = md5, contentType = "application/zip",
                    activeAttemptId = "cccccccccccccccccccccccccccccccc", activeCommitToken = "tok-clear-persist-fail",
                    activeBootSessionId = ArtifactUploadService.CurrentBootSessionId,
                    activeCommitExpiresAtUtc = 4102444800L, activePutExpiresAtUtc = 4102441200L
                };
                ArtifactUploadService.AttemptOutcome outClearFail = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(itemClearFail, _ => false, r => outClearFail = r));
                Assert.IsFalse(outClearFail.Succeeded);
                Assert.AreEqual(FeedbackFailureCodes.QueuePersistence, outClearFail.FailureCode);
                Assert.AreEqual(0, outClearFail.HttpStatusCode, "Clear-ticket persistence failure must report HTTP 0 so queue stays NeedsAction.");
                Assert.AreEqual("ticket_clear_persist_failed", outClearFail.Reason);
                Assert.AreEqual("tok-clear-persist-fail", itemClearFail.activeCommitToken, "Failed clear persistence must restore in-memory commit token.");
                Assert.AreEqual("cccccccccccccccccccccccccccccccc", itemClearFail.activeAttemptId);
                Assert.AreEqual(ArtifactUploadService.CurrentBootSessionId, itemClearFail.activeBootSessionId);
                Assert.AreEqual(4102444800L, itemClearFail.activeCommitExpiresAtUtc);
                Assert.AreEqual(4102441200L, itemClearFail.activePutExpiresAtUtc);

                Assert.IsTrue(server.Wait(3000), "Synthetic server did not finish all 21 requests.");
                Assert.AreEqual(21, paths.Count);
                Assert.AreEqual("GET /upload/v2/receipt", paths[10]);
                Assert.AreEqual("POST /upload/v2/presign", paths[11]);
                Assert.AreEqual("PUT " + putPath403b, paths[12]);
                Assert.AreEqual("POST /upload/v2/commit", paths[13]);
            }
            finally
            {
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                FeedbackUploadQueue.ClearQueue();
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                SetQueueStaticField("_queueKeyOverride", null);
                SetQueueStaticField("_backgroundRunning", false);
                SetQueueStaticField("_pendingUploads", null);
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.AppId = prevAppId;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.EnableDirectUploadV2 = prevV2;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator ArtifactUploadV2_IndeterminateReceiptPlusMissingZipStaysRecoverable_AndPut425AndPermanent400And403EventMatchPolicy()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevAppId = AnalyticsConfig.AppId;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            bool prevV2 = AnalyticsConfig.EnableDirectUploadV2;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;
            string queueKey = "zgs_v2_indeterminate_missing_" + Guid.NewGuid().ToString("N");

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06-indeterminate-missing-zip-recovery");
            string sha = ComputeSha256Hex(zipBytes);
            string md5 = ComputeMd5Base64(zipBytes);
            const string subIndet = "66666666666666666666666666666601";
            const string sub425 = "66666666666666666666666666666602";
            const string sub400 = "66666666666666666666666666666603";
            const string sub403Evt = "66666666666666666666666666666604";
            const string subF102ThenIndet = "66666666666666666666666666666605";

            // Case A (6 reqs): presign -> PUT -> commit disconnect -> ZIP deleted -> next round receipt 503 (Indeterminate)
            //                  -> commit 401 expired -> clears ticket -> missing ZIP MUST NOT mark Failed (stays NeedsAction!)
            //                  -> next round outer receipt returns confirmed -> PendingCount == 0!
            // Case B (2 reqs): PUT 425 keeps activeCommitToken.
            // Case C (2 reqs): Queue PUT 400 clears activeCommitToken and marks permanent Failed.
            // Case D (2 reqs): Queue PUT 403 emits QueuedSubmissionFailed with Retryable == true (matches Retrying state!).
            // Case E (6 reqs): Combined two-round fault: Round 1 presign -> PUT -> commit 401 with F102 clear persist fail
            //                  (uncertainDelivery remains false!) -> ZIP deleted -> Round 2 receipt 503 (Indeterminate)
            //                  -> commit 401 clear succeeds -> missing ZIP MUST stay NeedsAction (NOT Failed!) -> Round 3 receipt confirms!
            // Total = 6 + 2 + 2 + 2 + 6 = 18 requests.
            Task server = Task.Run(() =>
            {
                for (int i = 0; i < 18; i++)
                {
                    var req = ReadSingleHttpRequest(listener);
                    switch (i)
                    {
                        case 0:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1\",\"put_url\":\"http://127.0.0.1:{port}/staging/prod/feedback/TEST/{subIndet}/a.bin\",\"commit_token\":\"tok-indet-1\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 1:
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            break;
                        case 2:
                            req.Close();
                            continue;
                        case 3:
                            WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"receipt_temp_down\"}");
                            break;
                        case 4:
                            WriteHttpResponse(req.Stream, "401 Unauthorized", "{\"detail\":\"commit_token_expired\"}");
                            break;
                        case 5:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"lookup_state\":\"confirmed\",\"submission_id\":\"{subIndet}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt-indet-late-confirmed\"}}");
                            break;
                        case 6:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2\",\"put_url\":\"http://127.0.0.1:{port}/staging/prod/feedback/TEST/{sub425}/b.bin\",\"commit_token\":\"tok-put-425\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 7:
                            WriteHttpResponse(req.Stream, "425 Too Early", "<Error><Code>TooEarly</Code></Error>");
                            break;
                        case 8:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3\",\"put_url\":\"http://127.0.0.1:{port}/staging/prod/feedback/TEST/{sub400}/c.bin\",\"commit_token\":\"tok-put-400\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 9:
                            WriteHttpResponse(req.Stream, "400 Bad Request", "<Error><Code>InvalidDigest</Code></Error>");
                            break;
                        case 10:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4d4\",\"put_url\":\"http://127.0.0.1:{port}/staging/prod/feedback/TEST/{sub403Evt}/d.bin\",\"commit_token\":\"tok-put-403-evt\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 11:
                            WriteHttpResponse(req.Stream, "403 Forbidden", "<Error><Code>AccessDenied</Code></Error>");
                            break;
                        case 12:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5\",\"put_url\":\"http://127.0.0.1:{port}/staging/prod/feedback/TEST/{subF102ThenIndet}/e.bin\",\"commit_token\":\"tok-f102-indet\",\"put_expires_at\":4102444800,\"commit_expires_at\":4102444800}}");
                            break;
                        case 13:
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            break;
                        case 14:
                            WriteHttpResponse(req.Stream, "401 Unauthorized", "{\"detail\":\"commit_token_expired\"}");
                            break;
                        case 15:
                            WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"receipt_temp_down\"}");
                            break;
                        case 16:
                            WriteHttpResponse(req.Stream, "401 Unauthorized", "{\"detail\":\"commit_token_expired\"}");
                            break;
                        case 17:
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"ok\",\"lookup_state\":\"confirmed\",\"submission_id\":\"{subF102ThenIndet}\",\"original_sha256\":\"{sha}\",\"receipt_id\":\"rcpt-f102-then-indet-ok\"}}");
                            break;
                    }
                    req.Close();
                }
            });

            var observedFailures = new List<FeedbackUploadFailure>();
            Action<FeedbackUploadFailure> failureHandler = f => observedFailures.Add(f);
            FeedbackUploadQueue.QueuedSubmissionFailed += failureHandler;

            try
            {
                SetQueueStaticField("_queueKeyOverride", queueKey);
                SetQueueStaticField("_isProcessing", false);
                SetQueueStaticField("_pendingUploads", null);
                SetQueueStaticField("_tryUploadOverride", null);
                SetQueueStaticField("_tryUploadDetailedOverride", null);
                SetQueueStaticField("_persistQueueOverride", null);
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                FeedbackUploadQueue.Initialize();
                SetQueueStaticField("_backgroundRunning", true);

                AnalyticsConfig.ServerUrl = "http://127.0.0.1:" + port;
                AnalyticsConfig.UploadSecret = "synthetic-v2-secret";
                AnalyticsConfig.AppId = "TEST";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-uploads-1250000000";
                AnalyticsConfig.EnableDirectUploadV2 = true;
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (_, _) => true;

                // Case A: receipt Indeterminate + commit 401 + missing ZIP MUST stay NeedsAction (NOT Failed) and later confirm via receipt!
                string indetZip = Path.Combine(_tempDir, "indet_missing.zip");
                File.WriteAllBytes(indetZip, zipBytes);
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subIndet, indetZip, "TEST_1.0", "Tester"));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                File.Delete(indetZip);
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                var indetStatus = FeedbackUploadQueue.GetRecentSubmissions().First(s => s.SubmissionId == subIndet);
                Assert.AreEqual(FeedbackDeliveryState.NeedsAction, indetStatus.State, "Indeterminate receipt + missing ZIP must stay recoverable (NeedsAction), never permanent Failed.");
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(0, FeedbackUploadQueue.PendingCount, "Later confirmed receipt must still complete the submission.");

                // Case B: PUT 425 keeps activeCommitToken.
                string tmpZip = Path.Combine(_tempDir, "put_425.zip");
                File.WriteAllBytes(tmpZip, zipBytes);
                var item425 = new ArtifactUploadItem
                {
                    submissionId = sub425, idempotencyKey = sub425,
                    category = ArtifactCategories.Feedback, project = "TEST", payloadPath = tmpZip,
                    version = "TEST_1.0", fileSize = zipBytes.Length, fileSha256 = sha, contentMd5Base64 = md5, contentType = "application/zip"
                };
                ArtifactUploadService.AttemptOutcome out425 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(item425, _ => true, r => out425 = r));
                Assert.AreEqual(425, out425.HttpStatusCode);
                Assert.AreEqual("tok-put-425", item425.activeCommitToken, "PUT 425 must preserve activeCommitToken.");

                // Case C: Queue PUT 400 clears ticket and transitions to permanent Failed.
                string zip400 = Path.Combine(_tempDir, "put_400.zip");
                File.WriteAllBytes(zip400, zipBytes);
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(sub400, zip400, "TEST_1.0", "Tester"));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                var status400 = FeedbackUploadQueue.GetRecentSubmissions().First(s => s.SubmissionId == sub400);
                Assert.AreEqual(FeedbackDeliveryState.Failed, status400.State, "Permanent COS PUT 400 must remain Failed.");
                FeedbackUploadQueue.ClearQueue();

                // Case D: Queue PUT 403 emits QueuedSubmissionFailed with Retryable == true matching queue Retrying state.
                string zip403Evt = Path.Combine(_tempDir, "put_403_evt.zip");
                File.WriteAllBytes(zip403Evt, zipBytes);
                observedFailures.Clear();
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(sub403Evt, zip403Evt, "TEST_1.0", "Tester"));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                var failure403 = observedFailures.Last(f => f.SubmissionId == sub403Evt);
                Assert.IsTrue(failure403.Retryable, "PUT 403 failure notification must report Retryable=true matching Retrying queue state.");
                var status403Evt = FeedbackUploadQueue.GetRecentSubmissions().First(s => s.SubmissionId == sub403Evt);
                Assert.AreEqual(FeedbackDeliveryState.Retrying, status403Evt.State);
                FeedbackUploadQueue.ClearQueue();

                // Case E: Combined two-round fault: Round 1 fails clear persistence (F102 -> uncertainDelivery stays false),
                //         then ZIP disappears, Round 2 hits Indeterminate receipt + 401 -> MUST stay NeedsAction (NOT Failed!),
                //         and Round 3 confirms via receipt!
                string zipF102 = Path.Combine(_tempDir, "f102_then_indet.zip");
                File.WriteAllBytes(zipF102, zipBytes);
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subF102ThenIndet, zipF102, "TEST_1.0", "Tester"));
                int persistCalls = 0;
                // Persist calls during Round 1: (1) pre-attempt checkpoint -> ok, (2) pre-PUT ticket persist -> ok,
                // (3) post-commit-401 clear ticket -> FAIL!, (4) PersistFailedAttempt -> ok.
                SetQueueStaticField("_persistQueueOverride", (Func<string, bool>)(_ => (++persistCalls) != 3));
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                SetQueueStaticField("_persistQueueOverride", null);
                var statusAfterF102 = FeedbackUploadQueue.GetRecentSubmissions().First(s => s.SubmissionId == subF102ThenIndet);
                Assert.AreEqual(FeedbackDeliveryState.NeedsAction, statusAfterF102.State, "Round 1 F102 clear failure must stay NeedsAction.");

                File.Delete(zipF102);
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                var statusAfterIndet = FeedbackUploadQueue.GetRecentSubmissions().First(s => s.SubmissionId == subF102ThenIndet);
                Assert.AreEqual(FeedbackDeliveryState.NeedsAction, statusAfterIndet.State, "Round 2 Indeterminate receipt + missing ZIP after F102 must stay NeedsAction, never permanent Failed.");

                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(0, FeedbackUploadQueue.PendingCount, "Round 3 confirmed receipt must complete the submission.");

                Assert.IsTrue(server.Wait(3000), "Synthetic server did not finish all 18 requests.");
            }
            finally
            {
                SetQueueStaticField("_persistQueueOverride", null);
                FeedbackUploadQueue.QueuedSubmissionFailed -= failureHandler;
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                FeedbackUploadQueue.ClearQueue();
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                SetQueueStaticField("_queueKeyOverride", null);
                SetQueueStaticField("_backgroundRunning", false);
                SetQueueStaticField("_pendingUploads", null);
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.AppId = prevAppId;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.EnableDirectUploadV2 = prevV2;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator ArtifactUploadService_PresignGuardsAndLegacyFallbackVersionRejection()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevAppId = AnalyticsConfig.AppId;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            bool prevV2 = AnalyticsConfig.EnableDirectUploadV2;
            bool prevRequireReceipt = AnalyticsConfig.RequireFeedbackReceipt;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;

            string zipPath = Path.Combine(_tempDir, "guard_and_fallback.zip");
            byte[] zipBytes = Encoding.UTF8.GetBytes("PK\x05\x06guard-and-fallback-payload");
            File.WriteAllBytes(zipPath, zipBytes);
            string sha256 = ComputeSha256Hex(zipBytes);
            string md5 = ComputeMd5Base64(zipBytes);

            int putCount = 0;
            int requestCount = 0;
            int legacyPostCount = 0;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string baseUrl = $"http://127.0.0.1:{port}";

            const string strictSubId = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb06";
            string strictCanonicalReceiptId = FeedbackUploadQueue.ComputeCanonicalReceiptId("POB", strictSubId);

            Task server = Task.Run(() =>
            {
                // 0) Missing commit_token -> must NOT hit PUT
                // 1) Unexpected state -> must NOT hit PUT
                // 2-3) Presign 404 -> legacy /upload returning explicit receipt_version=2 -> must reject
                // 4-5) Presign 404 -> legacy /upload returning v0 with invalid non-URL "pending" -> must reject
                // 6-7) Presign 404 -> legacy /upload returning v0 with valid absolute .zip URL -> must accept when !RequireFeedbackReceipt
                // 8-9) Strict mode: Presign 404 -> legacy /upload v1 wrong project/non-canonical receipt_id -> must reject
                // 10-11) Strict mode: Presign 404 -> legacy /upload v1 matching project + canonical receipt_id -> must accept
                // 12-14) isLegacyNoId returning unverified 2xx (receipt_version=2) 3 times -> 3rd hits MaxLegacyUncertainRetries (terminal); 4th reopen MUST NOT POST!
                // 15) isLegacyNoId transport/500 failure -> increments & persists legacyUncertainRetries across reload
                // 16) isLegacyNoId unverified 2xx with persistItem=false -> rolls back legacyUncertainRetries & returns QueuePersistence
                // 17) isLegacyNoId transport/500 with persistItem=false -> rolls back legacyUncertainRetries & returns QueuePersistence
                while (true)
                {
                    SyntheticHttpRequest req;
                    try { req = ReadSingleHttpRequest(listener); }
                    catch (Exception) { break; }
                    int i = Interlocked.Increment(ref requestCount) - 1;
                    try
                    {
                        if (req.Method == "PUT")
                        {
                            Interlocked.Increment(ref putCount);
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            continue;
                        }

                        if (i == 0)
                        {
                            string putUrl = $"{baseUrl}/put-should-not-run-1";
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"a1\",\"put_url\":\"{putUrl}\",\"commit_token\":\"\"}}");
                        }
                        else if (i == 1)
                        {
                            string putUrl = $"{baseUrl}/put-should-not-run-2";
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"unknown_mode\",\"attempt_id\":\"a2\",\"put_url\":\"{putUrl}\",\"commit_token\":\"tok-2\"}}");
                        }
                        else if (i == 2 || i == 4 || i == 6 || i == 8 || i == 10)
                        {
                            WriteHttpResponse(req.Stream, "404 Not Found", "{\"detail\":\"not_found\"}");
                        }
                        else if (i == 3)
                        {
                            WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":2,\"status\":\"ok\",\"submission_id\":\"wrong-id\",\"original_sha256\":\"wrong-sha\",\"receipt_id\":\"rcpt-v2\",\"url\":\"https://example.invalid/bad.zip\"}");
                        }
                        else if (i == 5)
                        {
                            WriteHttpResponse(req.Stream, "200 OK", "{\"status\":\"ok\",\"url\":\"pending\"}");
                        }
                        else if (i == 7)
                        {
                            WriteHttpResponse(req.Stream, "200 OK", "{\"status\":\"ok\",\"url\":\"https://example.invalid/ok.zip\"}");
                        }
                        else if (i == 9)
                        {
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"status\":\"ok\",\"project\":\"WRONG\",\"submission_id\":\"{strictSubId}\",\"original_sha256\":\"{sha256}\",\"receipt_id\":\"non-canonical\"}}");
                        }
                        else if (i == 11)
                        {
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"receipt_version\":1,\"status\":\"ok\",\"project\":\"POB\",\"submission_id\":\"{strictSubId}\",\"original_sha256\":\"{sha256}\",\"receipt_id\":\"{strictCanonicalReceiptId}\"}}");
                        }
                        else if (i == 15 || i == 17)
                        {
                            Interlocked.Increment(ref legacyPostCount);
                            WriteHttpResponse(req.Stream, "500 Internal Server Error", "{\"detail\":\"legacy_server_error\"}");
                        }
                        else
                        {
                            Interlocked.Increment(ref legacyPostCount);
                            WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":2,\"status\":\"ok\",\"receipt_id\":\"rcpt-unknown\"}");
                        }
                    }
                    finally { req.Close(); }
                }
            });

            try
            {
                AnalyticsConfig.ServerUrl = baseUrl;
                AnalyticsConfig.UploadSecret = "test-secret";
                AnalyticsConfig.AppId = "POB";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-test-bucket-12345";
                AnalyticsConfig.EnableDirectUploadV2 = true;
                AnalyticsConfig.RequireFeedbackReceipt = false;
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (_, _) => true;

                ArtifactUploadItem MakeItem(string id) => new ArtifactUploadItem
                {
                    submissionId = id,
                    idempotencyKey = id,
                    category = ArtifactCategories.Feedback,
                    project = "POB",
                    payloadPath = zipPath,
                    version = "1.0",
                    fileSize = zipBytes.Length,
                    fileSha256 = sha256,
                    contentMd5Base64 = md5,
                    contentType = "application/zip"
                };

                ArtifactUploadService.AttemptOutcome o1 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb01"), (Func<ArtifactUploadItem, bool>)null, r => o1 = r));
                Assert.IsFalse(o1.Succeeded);
                Assert.AreEqual(FeedbackFailureCodes.ResponseProcessing, o1.FailureCode);
                Assert.AreEqual("missing_commit_token", o1.Reason);
                Assert.AreEqual(0, putCount);
                Assert.IsTrue(File.Exists(zipPath));

                ArtifactUploadService.AttemptOutcome o2 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb02"), (Func<ArtifactUploadItem, bool>)null, r => o2 = r));
                Assert.IsFalse(o2.Succeeded);
                Assert.AreEqual(FeedbackFailureCodes.ResponseProcessing, o2.FailureCode);
                Assert.AreEqual("unexpected_presign_state", o2.Reason);
                Assert.AreEqual(0, putCount);
                Assert.IsTrue(File.Exists(zipPath));

                ArtifactUploadService.AttemptOutcome o3 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb03"), (Func<ArtifactUploadItem, bool>)null, r => o3 = r));
                Assert.IsFalse(o3.Succeeded, "Explicit unknown receipt_version=2 must not fall back to unversioned legacy compat.");
                Assert.AreEqual(FeedbackFailureCodes.ResponseProcessing, o3.FailureCode);
                Assert.AreEqual("legacy_ack_unverified", o3.Reason);

                ArtifactUploadService.AttemptOutcome o3b = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb04"), (Func<ArtifactUploadItem, bool>)null, r => o3b = r));
                Assert.IsFalse(o3b.Succeeded, "v0 legacy response with non-URL 'pending' must be rejected.");
                Assert.AreEqual("legacy_ack_unverified", o3b.Reason);

                ArtifactUploadService.AttemptOutcome o4 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb05"), (Func<ArtifactUploadItem, bool>)null, r => o4 = r));
                Assert.IsTrue(o4.Succeeded, "Unversioned receipt_version=0 legacy response with valid .zip URL must remain accepted when RequireFeedbackReceipt=false.");

                // Strict RequireFeedbackReceipt=true parity with FeedbackDeliveryState.TryReadReceipt
                AnalyticsConfig.RequireFeedbackReceipt = true;
                ArtifactUploadService.AttemptOutcome o5 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem(strictSubId), (Func<ArtifactUploadItem, bool>)null, r => o5 = r));
                Assert.IsFalse(o5.Succeeded, "Strict v1 fallback MUST reject mismatched project / non-canonical receipt_id.");
                Assert.AreEqual("legacy_ack_unverified", o5.Reason);

                ArtifactUploadService.AttemptOutcome o6 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(MakeItem(strictSubId), (Func<ArtifactUploadItem, bool>)null, r => o6 = r));
                Assert.IsTrue(o6.Succeeded, "Strict v1 fallback MUST accept matching project and canonical receipt_id.");

                // isLegacyNoId unverified 2xx persists legacyUncertainRetries across fresh ArtifactQueueStore snapshots & reloads!
                AnalyticsConfig.RequireFeedbackReceipt = false;
                string legacyStoreDir = Path.Combine(_tempDir, "legacy_retry_persist_store");
                var legacyStore0 = new ArtifactQueueStore(legacyStoreDir, forceWindowsSlotMode: true, freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
                legacyStore0.Initialize();
                var legacySeed = new ArtifactUploadItem
                {
                    category = ArtifactCategories.Feedback,
                    project = "POB",
                    version = "1.0",
                    contentType = "application/zip",
                    isLegacyNoId = true
                };
                Assert.IsTrue(legacyStore0.TryEnqueueFromFile(zipPath, legacySeed, out _, out _));

                ArtifactUploadService.AttemptOutcome l1 = default, l2 = default, l3 = default;
                for (int round = 1; round <= 3; round++)
                {
                    var reopenedStore = new ArtifactQueueStore(legacyStoreDir, forceWindowsSlotMode: true, freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
                    reopenedStore.Initialize();
                    ArtifactUploadItem freshSnapshot = reopenedStore.GetSnapshot().Single();
                    Assert.AreEqual(round - 1, freshSnapshot.legacyUncertainRetries);
                    ArtifactUploadService.AttemptOutcome current = default;
                    yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(reopenedStore, freshSnapshot, r => current = r));
                    if (round == 1) l1 = current;
                    else if (round == 2) l2 = current;
                    else l3 = current;
                }
                Assert.IsFalse(l1.Succeeded);
                Assert.IsFalse(l1.TerminalFailure);
                Assert.IsFalse(l2.Succeeded);
                Assert.IsFalse(l2.TerminalFailure);
                Assert.IsFalse(l3.Succeeded);
                Assert.IsTrue(l3.TerminalFailure, "3rd unverified 2xx across reloaded snapshots must terminate as legacy_unverifiable.");
                Assert.AreEqual("legacy_unverifiable", l3.Reason);
                Assert.AreEqual(3, Volatile.Read(ref legacyPostCount));

                // 4th reopen WITHOUT tombstone cleanup (e.g. crash before MarkTerminal): MUST terminate BEFORE issuing any 4th POST!
                var reopenedStore4 = new ArtifactQueueStore(legacyStoreDir, forceWindowsSlotMode: true, freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
                reopenedStore4.Initialize();
                ArtifactUploadItem exhaustedSnapshot = reopenedStore4.GetSnapshot().Single();
                Assert.AreEqual(3, exhaustedSnapshot.legacyUncertainRetries);
                ArtifactUploadService.AttemptOutcome l4 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(reopenedStore4, exhaustedSnapshot, r => l4 = r));
                Assert.IsFalse(l4.Succeeded);
                Assert.IsTrue(l4.TerminalFailure, "Already-exhausted legacy item must terminate before issuing any 4th POST.");
                Assert.AreEqual("legacy_unverifiable", l4.Reason);
                Assert.AreEqual(3, Volatile.Read(ref legacyPostCount), "Exhausted legacy item must NOT fire a 4th HTTP POST.");

                // Transport/500 failure branch on isLegacyNoId must also durably persist legacyUncertainRetries across reload.
                string legacyTransportDir = Path.Combine(_tempDir, "legacy_transport_persist_store");
                var transportStore0 = new ArtifactQueueStore(legacyTransportDir, forceWindowsSlotMode: true, freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
                transportStore0.Initialize();
                Assert.IsTrue(transportStore0.TryEnqueueFromFile(zipPath, new ArtifactUploadItem
                {
                    category = ArtifactCategories.Feedback,
                    project = "POB",
                    version = "1.0",
                    contentType = "application/zip",
                    isLegacyNoId = true
                }, out _, out _));
                ArtifactUploadService.AttemptOutcome l500 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(transportStore0, transportStore0.GetSnapshot().Single(), r => l500 = r));
                Assert.IsFalse(l500.Succeeded);
                Assert.IsFalse(l500.TerminalFailure);
                var transportStoreReload = new ArtifactQueueStore(legacyTransportDir, forceWindowsSlotMode: true, freeDiskBytesProvider: _ => 1024L * 1024 * 1024);
                transportStoreReload.Initialize();
                Assert.AreEqual(1, transportStoreReload.GetSnapshot().Single().legacyUncertainRetries,
                    "Transport failure branch must persist legacyUncertainRetries across store reload.");

                // Persistence failure rollback on both unverified 2xx and 500 transport failure branches!
                var persistFail2xxItem = new ArtifactUploadItem
                {
                    category = ArtifactCategories.Feedback,
                    project = "POB",
                    payloadPath = zipPath,
                    version = "1.0",
                    fileSize = zipBytes.Length,
                    contentType = "application/zip",
                    isLegacyNoId = true,
                    legacyUncertainRetries = 2
                };
                ArtifactUploadService.AttemptOutcome pf2xx = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(persistFail2xxItem, _ => false, r => pf2xx = r));
                Assert.IsFalse(pf2xx.Succeeded);
                Assert.IsFalse(pf2xx.TerminalFailure);
                Assert.AreEqual(FeedbackFailureCodes.QueuePersistence, pf2xx.FailureCode);
                Assert.AreEqual("legacy_retry_persist_failed", pf2xx.Reason);
                Assert.AreEqual(2, persistFail2xxItem.legacyUncertainRetries, "Unverified 2xx branch must roll back retry counter when persistence fails.");

                var persistFail500Item = new ArtifactUploadItem
                {
                    category = ArtifactCategories.Feedback,
                    project = "POB",
                    payloadPath = zipPath,
                    version = "1.0",
                    fileSize = zipBytes.Length,
                    contentType = "application/zip",
                    isLegacyNoId = true,
                    legacyUncertainRetries = 2
                };
                ArtifactUploadService.AttemptOutcome pf500 = default;
                yield return DriveCoroutine(ArtifactUploadService.ExecuteUploadAttempt(persistFail500Item, _ => false, r => pf500 = r));
                Assert.IsFalse(pf500.Succeeded);
                Assert.IsFalse(pf500.TerminalFailure);
                Assert.AreEqual(FeedbackFailureCodes.QueuePersistence, pf500.FailureCode);
                Assert.AreEqual("legacy_retry_persist_failed", pf500.Reason);
                Assert.AreEqual(2, persistFail500Item.legacyUncertainRetries, "Transport failure branch must roll back retry counter when persistence fails.");

                Assert.AreEqual(6, Volatile.Read(ref legacyPostCount));
                Assert.AreEqual(18, Volatile.Read(ref requestCount));
            }
            finally
            {
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.AppId = prevAppId;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.EnableDirectUploadV2 = prevV2;
                AnalyticsConfig.RequireFeedbackReceipt = prevRequireReceipt;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        [UnityTest]
        public IEnumerator FeedbackUploadQueue_V2CheckpointSurvivesConcurrentListClone_AndAbortsPutIfRemoved()
        {
            string prevServer = AnalyticsConfig.ServerUrl;
            string prevSecret = AnalyticsConfig.UploadSecret;
            string prevAppId = AnalyticsConfig.AppId;
            string prevBucket = AnalyticsConfig.ExpectedCosBucketAppId;
            bool prevV2 = AnalyticsConfig.EnableDirectUploadV2;
            string prevDomain = AnalyticsConfig.ArtifactUploadDomain;
            string queueKey = "zgs_test_v2_clone_" + Guid.NewGuid().ToString("N");

            string zipPathA = Path.Combine(_tempDir, "clone_case_a.zip");
            string zipPathB = Path.Combine(_tempDir, "clone_case_b.zip");
            string zipPathOld = Path.Combine(_tempDir, "old_token_missing.zip");
            File.WriteAllBytes(zipPathA, Encoding.UTF8.GetBytes("PK\x05\x06clone-case-a"));
            File.WriteAllBytes(zipPathB, Encoding.UTF8.GetBytes("PK\x05\x06clone-case-b"));
            File.WriteAllBytes(zipPathOld, Encoding.UTF8.GetBytes("PK\x05\x06old-token-missing"));
            const string subA = "cccccccccccccccccccccccccccccc01";
            const string subB = "cccccccccccccccccccccccccccccc02";
            const string subC = "cccccccccccccccccccccccccccccc03";
            const string subOld = "cccccccccccccccccccccccccccccc04";
            const string subOldRetry = "cccccccccccccccccccccccccccccc05";
            const string subOldZero = "cccccccccccccccccccccccccccccc06";

            var presignAReceived = new ManualResetEventSlim(false);
            var releasePresignA = new ManualResetEventSlim(false);
            var putAReceived = new ManualResetEventSlim(false);
            var releasePutA = new ManualResetEventSlim(false);
            var presignBReceived = new ManualResetEventSlim(false);
            var releasePresignB = new ManualResetEventSlim(false);
            int putCount = 0;
            int requestCount = 0;

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string baseUrl = $"http://127.0.0.1:{port}";

            // Keep accepting until listener.Stop() so any unexpected extra PUT is directly observed by putCount!
            Task server = Task.Run(() =>
            {
                while (true)
                {
                    SyntheticHttpRequest req;
                    try { req = ReadSingleHttpRequest(listener); }
                    catch (Exception) { break; }
                    int idx = Interlocked.Increment(ref requestCount);
                    try
                    {
                        if (req.Method == "PUT")
                        {
                            Interlocked.Increment(ref putCount);
                            if (req.Path == "/put-a")
                            {
                                putAReceived.Set();
                                releasePutA.Wait(5000);
                            }
                            WriteHttpResponse(req.Stream, "200 OK", string.Empty);
                            continue;
                        }

                        if (idx == 1)
                        {
                            presignAReceived.Set();
                            releasePresignA.Wait(5000);
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"att-clone-a\",\"put_url\":\"{baseUrl}/put-a\",\"commit_token\":\"tok-survived-clone\",\"commit_expires_at\":0}}");
                        }
                        else if (idx == 3)
                        {
                            WriteHttpResponse(req.Stream, "503 Service Unavailable", "{\"detail\":\"transient_commit_error\"}");
                        }
                        else if (idx == 4)
                        {
                            presignBReceived.Set();
                            releasePresignB.Wait(5000);
                            WriteHttpResponse(req.Stream, "200 OK", $"{{\"state\":\"presigned\",\"attempt_id\":\"att-removed-b\",\"put_url\":\"{baseUrl}/put-b\",\"commit_token\":\"tok-must-abort\"}}");
                        }
                        else if (req.Path == "/upload/v2/receipt")
                        {
                            WriteHttpResponse(req.Stream, "200 OK", "{\"receipt_version\":1,\"receipt_protocol\":\"v2-inflight-aware\",\"status\":\"not_found\",\"lookup_state\":\"definitely_not_received\"}");
                        }
                        else if (req.Path == "/upload/v2/commit")
                        {
                            WriteHttpResponse(req.Stream, "401 Unauthorized", "{\"detail\":\"commit_token_expired\"}");
                        }
                        else
                        {
                            WriteHttpResponse(req.Stream, "500 Internal Server Error", "{}");
                        }
                    }
                    finally { req.Close(); }
                }
            });

            var observedFailures = new List<FeedbackUploadFailure>();
            Action<FeedbackUploadFailure> failSpy = f => observedFailures.Add(f);

            try
            {
                FeedbackUploadQueue.QueuedSubmissionFailed += failSpy;
                SetQueueStaticField("_queueKeyOverride", queueKey);
                SetQueueStaticField("_pendingUploads", null);
                SetQueueStaticField("_recentSubmissions", null);
                SetQueueStaticField("_backgroundRunning", true);
                AnalyticsConfig.ServerUrl = baseUrl;
                AnalyticsConfig.UploadSecret = "test-secret";
                AnalyticsConfig.AppId = "POB";
                AnalyticsConfig.ExpectedCosBucketAppId = "zgs-test-bucket-12345";
                AnalyticsConfig.EnableDirectUploadV2 = true;
                AnalyticsConfig.ArtifactUploadDomain = "prod";
                ArtifactUploadService._testPutTargetValidatorOverride = (_, _) => true;

                // Subcase 1: clone _pendingUploads mid-presign & verify token + lastAttemptAt > 0 persisted STRICTLY BEFORE PUT dispatch!
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subA, zipPathA, "POB_1.0", "Tester"));
                string prePutPersistedJson = null;
                int prePutHookCalls = 0;
                ArtifactUploadService._testBeforePutDispatchHook = hookItem =>
                {
                    if (hookItem != null && hookItem.submissionId == subA)
                    {
                        prePutHookCalls++;
                        prePutPersistedJson = PlayerPrefs.GetString(queueKey, string.Empty);
                    }
                };
                IEnumerator procA = FeedbackUploadQueue.ProcessPendingUploads();
                var stackA = new Stack<IEnumerator>();
                stackA.Push(procA);
                bool clonedA = false;
                bool observedPutA = false;
                float deadlineA = Time.realtimeSinceStartup + 15f;
                while (stackA.Count > 0)
                {
                    Assert.Less(Time.realtimeSinceStartup, deadlineA, "Subcase 1 exceeded deadline.");
                    if (!clonedA && presignAReceived.IsSet)
                    {
                        var cur = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                            .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        var clonedList = cur.Select(p => (FeedbackUploadQueue.PendingUpload)typeof(FeedbackUploadQueue.PendingUpload)
                            .GetMethod("Copy", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(p, null)).ToList();
                        SetQueueStaticField("_pendingUploads", clonedList);
                        clonedA = true;
                        releasePresignA.Set();
                    }
                    if (!observedPutA && putAReceived.IsSet)
                    {
                        observedPutA = true;
                        releasePutA.Set();
                    }
                    IEnumerator top = stackA.Peek();
                    if (!top.MoveNext()) { (stackA.Pop() as IDisposable)?.Dispose(); continue; }
                    if (top.Current is IEnumerator nested) { stackA.Push(nested); continue; }
                    yield return null;
                }
                ArtifactUploadService._testBeforePutDispatchHook = null;
                Assert.IsTrue(clonedA);
                Assert.IsTrue(observedPutA);
                Assert.AreEqual(1, prePutHookCalls);
                Assert.AreEqual(1, putCount);
                TestQueueEnvelope prePutEnv = JsonUtility.FromJson<TestQueueEnvelope>(prePutPersistedJson);
                Assert.IsNotNull(prePutEnv);
                Assert.IsFalse(string.IsNullOrEmpty(prePutEnv.payload));
                TestQueueWrapper prePutWrapper = JsonUtility.FromJson<TestQueueWrapper>(prePutEnv.payload);
                Assert.IsNotNull(prePutWrapper?.items);
                TestPendingUploadDto subADto = prePutWrapper.items.Single(x => x.submissionId == subA);
                Assert.AreEqual("tok-survived-clone", subADto.activeCommitToken, "Ticket must be persisted before PUT dispatch.");
                Assert.Greater(subADto.lastAttemptAt, 0L, "lastAttemptAt must be strictly > 0 before PUT dispatch.");

                // Subcase 2: subB removed mid-presign AND replaced by DIFFERENT submission subC at the SAME zipPathB!
                // subB's PersistCheckpoint MUST NOT bind to subC, MUST abort PUT, and MUST leave subC untouched!
                FeedbackUploadQueue.ClearQueue();
                SetQueueStaticField("_backgroundRunning", true);
                observedFailures.Clear();
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subB, zipPathB, "POB_1.0", "Tester"));
                IEnumerator procB = FeedbackUploadQueue.ProcessPendingUploads();
                var stackB = new Stack<IEnumerator>();
                stackB.Push(procB);
                bool replacedBWithC = false;
                float deadlineB = Time.realtimeSinceStartup + 15f;
                while (stackB.Count > 0)
                {
                    Assert.Less(Time.realtimeSinceStartup, deadlineB, "Subcase 2 exceeded deadline.");
                    if (!replacedBWithC && presignBReceived.IsSet)
                    {
                        var cur = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                            .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        cur.Clear();
                        Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subC, zipPathB, "POB_1.0", "Tester"));
                        replacedBWithC = true;
                        releasePresignB.Set();
                    }
                    IEnumerator top = stackB.Peek();
                    if (!top.MoveNext()) { (stackB.Pop() as IDisposable)?.Dispose(); continue; }
                    if (top.Current is IEnumerator nested) { stackB.Push(nested); continue; }
                    yield return null;
                }
                Assert.IsTrue(replacedBWithC);
                Assert.AreEqual(1, putCount, "PUT MUST be aborted when subB was replaced by subC at the same zipPath.");
                Assert.IsTrue(observedFailures.Any(f => f.SubmissionId == subB && f.Reason == "ticket_persist_failed"));
                var afterReplace = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                Assert.AreEqual(1, afterReplace.Count);
                Assert.AreEqual(subC, afterReplace[0].submissionId);
                Assert.IsTrue(string.IsNullOrEmpty(afterReplace[0].activeCommitToken), "Replacement subC must never receive subB's commit token.");
                Assert.IsTrue(File.Exists(zipPathB), "Replacement subC's ZIP must remain intact.");

                // Subcase 3 (I6): Old token-only record (updatedAt 600s ago, expiry=0, lastAttemptAt=0) driven through full ProcessPendingUploads()
                // must NOT have its grace anchor reset by SetDeliveryState(Uploading): definitely_not_received + expired token + missing ZIP -> Failed (not stuck NeedsAction)!
                FeedbackUploadQueue.ClearQueue();
                SetQueueStaticField("_backgroundRunning", true);
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subOld, zipPathOld, "POB_1.0", "Tester"));
                long nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var oldList = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                oldList[0].activeCommitToken = "tok-old-expired";
                oldList[0].activeCommitExpiresAtUtc = 0;
                oldList[0].lastAttemptAt = 0;
                oldList[0].createdAt = nowSec - 700;
                oldList[0].updatedAt = nowSec - 600;
                File.Delete(zipPathOld);

                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                Assert.AreEqual(1, FeedbackUploadQueue.PendingCount);
                var afterOld = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                Assert.AreEqual(FeedbackDeliveryState.Failed, afterOld[0].deliveryState,
                    "Expired token-only grace window must not be reset by SetDeliveryState(Uploading).");
                Assert.AreEqual("file_missing", afterOld[0].lastFailureReason);

                // Subcase 3b (I6): Manual RetrySubmission() before ProcessPendingUploads() must pin legacy anchor instead of resetting grace window!
                FeedbackUploadQueue.ClearQueue();
                SetQueueStaticField("_backgroundRunning", true);
                File.WriteAllBytes(zipPathOld, Encoding.UTF8.GetBytes("PK\x05\x06old-token-retry"));
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subOldRetry, zipPathOld, "POB_1.0", "Tester"));
                var oldRetryList = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                oldRetryList[0].activeCommitToken = "tok-old-retry-expired";
                oldRetryList[0].activeCommitExpiresAtUtc = 0;
                oldRetryList[0].lastAttemptAt = 0;
                oldRetryList[0].createdAt = nowSec - 700;
                oldRetryList[0].updatedAt = nowSec - 600;
                File.Delete(zipPathOld);
                Assert.IsTrue(FeedbackSubmissionService.RetrySubmission(subOldRetry));
                Assert.AreEqual(nowSec - 600, oldRetryList[0].lastAttemptAt,
                    "RetrySubmission must preserve the expired legacy ticket anchor before refreshing UI updatedAt.");
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                var afterOldRetry = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                Assert.AreEqual(FeedbackDeliveryState.Failed, afterOldRetry[0].deliveryState,
                    "Manual RetrySubmission must not extend an expired token-only grace window.");
                Assert.AreEqual("file_missing", afterOldRetry[0].lastFailureReason);

                // Subcase 3c (I6): Legacy token-only record with updatedAt == 0 and createdAt 700s ago must fall back to createdAt (not Uploading timestamp)!
                FeedbackUploadQueue.ClearQueue();
                SetQueueStaticField("_backgroundRunning", true);
                File.WriteAllBytes(zipPathOld, Encoding.UTF8.GetBytes("PK\x05\x06old-token-zero-updated"));
                Assert.IsTrue(FeedbackUploadQueue.TryEnqueue(subOldZero, zipPathOld, "POB_1.0", "Tester"));
                var oldZeroList = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                oldZeroList[0].activeCommitToken = "tok-old-zero-expired";
                oldZeroList[0].activeCommitExpiresAtUtc = 0;
                oldZeroList[0].lastAttemptAt = 0;
                oldZeroList[0].createdAt = nowSec - 700;
                oldZeroList[0].updatedAt = 0;
                File.Delete(zipPathOld);
                yield return DriveCoroutine(FeedbackUploadQueue.ProcessPendingUploads());
                var afterOldZero = (List<FeedbackUploadQueue.PendingUpload>)typeof(FeedbackUploadQueue)
                    .GetField("_pendingUploads", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                Assert.AreEqual(FeedbackDeliveryState.Failed, afterOldZero[0].deliveryState,
                    "Legacy token-only record with updatedAt=0 must anchor at createdAt instead of freshly-written Uploading updatedAt.");
                Assert.AreEqual("file_missing", afterOldZero[0].lastFailureReason);
            }
            finally
            {
                ArtifactUploadService._testBeforePutDispatchHook = null;
                FeedbackUploadQueue.QueuedSubmissionFailed -= failSpy;
                releasePresignA.Set();
                releasePutA.Set();
                releasePresignB.Set();
                presignAReceived.Dispose();
                releasePresignA.Dispose();
                putAReceived.Dispose();
                releasePutA.Dispose();
                presignBReceived.Dispose();
                releasePresignB.Dispose();
                ArtifactUploadService._testPutTargetValidatorOverride = null;
                listener.Stop();
                try { server.Wait(1000); } catch { }
                FeedbackUploadQueue.ClearQueue();
                PlayerPrefs.DeleteKey(queueKey);
                PlayerPrefs.DeleteKey(queueKey + ".backup");
                PlayerPrefs.Save();
                SetQueueStaticField("_queueKeyOverride", null);
                SetQueueStaticField("_backgroundRunning", false);
                SetQueueStaticField("_pendingUploads", null);
                SetQueueStaticField("_recentSubmissions", null);
                AnalyticsConfig.ServerUrl = prevServer;
                AnalyticsConfig.UploadSecret = prevSecret;
                AnalyticsConfig.AppId = prevAppId;
                AnalyticsConfig.ExpectedCosBucketAppId = prevBucket;
                AnalyticsConfig.EnableDirectUploadV2 = prevV2;
                AnalyticsConfig.ArtifactUploadDomain = prevDomain;
            }
        }

        private sealed class SyntheticHttpRequest
        {
            public TcpClient Client;
            public NetworkStream Stream;
            public string Method;
            public string Path;
            public byte[] Body;
            public void Close() { try { Stream?.Dispose(); } catch { } try { Client?.Dispose(); } catch { } }
        }

        private static SyntheticHttpRequest ReadSingleHttpRequest(TcpListener listener)
        {
            TcpClient client = listener.AcceptTcpClient();
            NetworkStream stream = client.GetStream();
            stream.ReadTimeout = 5000;
            var header = new StringBuilder();
            while (header.Length < 32768 && !header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                int b = stream.ReadByte();
                if (b < 0) throw new IOException("Incomplete HTTP header.");
                header.Append((char)b);
            }
            string headerText = header.ToString();
            string firstLine = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
            string[] parts = firstLine.Split(' ');
            string method = parts.Length > 0 ? parts[0] : string.Empty;
            string path = parts.Length > 1 ? parts[1] : string.Empty;
            var clMatch = System.Text.RegularExpressions.Regex.Match(headerText, @"(?im)^Content-Length:\s*(\d+)");
            int length = clMatch.Success ? int.Parse(clMatch.Groups[1].Value) : 0;
            byte[] body = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(body, offset, length - offset);
                if (read <= 0) throw new IOException("Incomplete HTTP body.");
                offset += read;
            }
            return new SyntheticHttpRequest { Client = client, Stream = stream, Method = method, Path = path, Body = body };
        }

        private static void WriteHttpResponse(NetworkStream stream, string status, string body)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
            string head = $"HTTP/1.1 {status}\r\nContent-Length: {bodyBytes.Length}\r\nContent-Type: application/json\r\nX-Request-ID: synthetic-v2\r\nConnection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            stream.Write(headBytes, 0, headBytes.Length);
            if (bodyBytes.Length > 0) stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        private static IEnumerator DriveCoroutine(IEnumerator root)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(root);
            float deadline = Time.realtimeSinceStartup + 15f;
            try
            {
                while (stack.Count > 0)
                {
                    Assert.Less(Time.realtimeSinceStartup, deadline, "Test coroutine exceeded deadline.");
                    IEnumerator current = stack.Peek();
                    if (!current.MoveNext()) { (stack.Pop() as IDisposable)?.Dispose(); continue; }
                    if (current.Current is IEnumerator nested) { stack.Push(nested); continue; }
                    yield return null;
                }
            }
            finally { while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose(); }
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static string ComputeMd5Base64(byte[] data)
        {
            using var md5 = MD5.Create();
            return Convert.ToBase64String(md5.ComputeHash(data));
        }

        private static int FindSubsequence(byte[] haystack, byte[] needle, int start, int maxStart)
        {
            int limit = Math.Min(maxStart, haystack.Length - needle.Length);
            for (int i = start; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static void SetQueueStaticField(string name, object value)
        {
            FieldInfo field = typeof(FeedbackUploadQueue).GetField(name, BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(field, name);
            field.SetValue(null, value);
        }

        [Serializable]
        private sealed class TestQueueEnvelope
        {
            public int schemaVersion;
            public string payload;
            public string checksum;
        }

        [Serializable]
        private sealed class TestQueueWrapper
        {
            public List<TestPendingUploadDto> items;
        }

        [Serializable]
        private sealed class TestPendingUploadDto
        {
            public string submissionId;
            public string activeCommitToken;
            public long lastAttemptAt;
        }
    }
}
