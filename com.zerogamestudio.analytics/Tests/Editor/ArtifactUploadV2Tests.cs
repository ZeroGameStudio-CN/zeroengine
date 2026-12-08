using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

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
    }
}
