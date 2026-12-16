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
    }
}
