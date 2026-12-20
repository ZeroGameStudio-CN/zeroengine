using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZGS.Analytics.Tests.Editor
{
    /// <summary>
    /// Astra I2 reliability contract tests for SDK 3.0 Event Transport v2:
    ///   - Mid-write crash truncation & mid-segment corruption isolation
    ///   - Sparse ACK persistence ([ok, 429, ok]) without skipping unacked items
    ///   - Auth 401/403 pause without losing queued events
    ///   - 413 payload bisection + singleton quarantine
    ///   - Retry-After (seconds + RFC1123 HTTP-date) floored Full Jitter
    ///   - Cloudflare HTML 200 challenge rejection & incomplete batch response retention
    ///   - MemoryOnlyEventStore explicit lossy contract & NaN/surrogate JSON safety
    /// </summary>
    [TestFixture]
    public sealed class AnalyticsV2BatchTransportTests
    {
        private string _tempDir;
        private readonly List<IDisposable> _disposables = new();

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "zgs_sdk3_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _disposables.Count - 1; i >= 0; i--)
            {
                try { _disposables[i].Dispose(); } catch { }
            }
            _disposables.Clear();
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        private FileEventQueueStore OpenStore(string name, int maxEvents = 100, long minFreeBytes = 0)
        {
            var s = new FileEventQueueStore(Path.Combine(_tempDir, name), maxEvents: maxEvents, minFreeDiskBytes: minFreeBytes);
            _disposables.Add(s);
            return s;
        }

        private static string V2Id(char fill) => "POB:" + new string(fill, 32);

        // Only for the uniquely named, empty stores opened by the constructor tests.
        internal sealed class EmptyEditorStores : IDisposable
        {
            internal readonly string AppId = "TST" + Guid.NewGuid().ToString("N").ToUpperInvariant();

            public void Dispose()
            {
                foreach (string queue in new[] { "events_v2", "diagnostics_v2" })
                {
                    string dir = Path.Combine(UnityEngine.Application.persistentDataPath, "zgs_analytics", "editor", queue, AppId);
                    if (!Directory.Exists(dir)) continue;
                    File.Delete(Path.Combine(dir, ".store.lock"));
                    Directory.Delete(dir);
                }
            }
        }

        [Test]
        public void ExistingMixedStore_PlayerLeavesEditorRowsOnDiskWithoutSendingOrAcknowledging()
        {
            string dir = Path.Combine(_tempDir, "mixed");
            using (var old = new FileEventQueueStore(dir, minFreeDiskBytes: 0))
            {
                Assert.IsTrue(old.Enqueue(V2Id('a'), "{\"is_editor\":true}", true));
                Assert.IsTrue(old.Enqueue(V2Id('b'), "{\"is_editor\":false,\"props\":{\"is_editor\":true}}", true));
            }
            var mixedSegment = Directory.GetFiles(dir, "seg_*.jsonl")[0];
            byte[] before = File.ReadAllBytes(mixedSegment);
            using (var player = new FileEventQueueStore(dir, 100, 65536, preserveEditorRows: true, minFreeDiskBytes: 0))
            {
                var batch = player.PeekBatch(25, 65536);
                Assert.AreEqual(1, batch.Count);
                Assert.AreEqual(V2Id('b'), batch[0].EventId);
                Assert.IsTrue(player.Enqueue(V2Id('c'), "{\"is_editor\":false}", true));
                CollectionAssert.AreEqual(before, File.ReadAllBytes(mixedSegment));
                var both = player.PeekBatch(25, 65536);
                Assert.AreEqual(2, both.Count);
                player.MarkAcknowledged(new[] { both[0].SequenceId, both[1].SequenceId });
                player.FlushPersistence();
            }
            Assert.AreEqual(1, Directory.GetFiles(dir, "seg_*.jsonl").Length);
            using var original = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            Assert.AreEqual(1, original.Count);
            Assert.AreEqual(V2Id('a'), original.PeekBatch(25, 65536)[0].EventId);
        }

        private static readonly BatchHttpResult Unauthorized =
            new(false, 401, "{\"detail\":\"unauthorized\"}", null, false);

        [Test]
        public void ConsecutiveCredentialRejections_PauseUntilReinitialized_AndKeepTheSameEvent()
        {
            var store = OpenStore("auth_stop");
            string id = V2Id('c');
            Assert.IsTrue(store.Enqueue(id, "{\"event_id\":\"" + id + "\"}", true));
            double now = 5;
            var http = new FakeHttpClient(Unauthorized, Unauthorized);
            using var old = new BatchEventTransport("https://example.invalid", "invalid", "POB", store,
                http, nowSeconds: () => now, nextRandomUnit: () => 0);
            Assert.AreEqual(1, old.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            now += 61;
            Assert.AreEqual(1, old.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            now += 86400;
            Assert.AreEqual(0, old.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(2, http.CapturedRequests.Count);
            Assert.AreEqual(id, store.PeekBatch(1, 4096)[0].EventId);
            string ok = "{\"schema_version\":2,\"ok\":true,\"total\":1,\"results\":[{\"index\":0,\"event_id\":\"" +
                        id + "\",\"status\":\"accepted\",\"http_status\":200}]}";
            using var next = new BatchEventTransport("https://example.invalid", "updated", "POB", store,
                new FakeHttpClient(new BatchHttpResult(false, 200, ok, null, false)), nowSeconds: () => now);
            Assert.AreEqual(1, next.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(0, store.Count);
        }

        [TestCase(401, true, null)]
        [TestCase(401, false, "600")]
        [TestCase(403, false, null)]
        [TestCase(503, false, null)]
        [TestCase(0, false, null)]
        [TestCase(401, false, null, "{\"detail\":\"temporary\"}")]
        public void TransientFailureBreaksTheUnauthorizedStreak(int status, bool html, string retryAfter, string body = null)
        {
            var store = OpenStore("auth_transient");
            Assert.IsTrue(store.Enqueue(V2Id('c'), "{}", true));
            double now = 1;
            var transient = new BatchHttpResult(status == 0, status, body ?? Unauthorized.BodyText, retryAfter, html);
            var http = new FakeHttpClient(Unauthorized, transient, Unauthorized);
            using var sender = new BatchEventTransport("https://example.invalid", "bad", "POB",
                store, http, nowSeconds: () => now, nextRandomUnit: () => 0);
            for (int i = 0; i < 3; i++)
            {
                sender.FlushOnceAsyncForTests().GetAwaiter().GetResult();
                Assert.IsFalse(double.IsInfinity(sender.NotBeforeSeconds));
                now += 601;
            }
            Assert.AreEqual(3, http.CapturedRequests.Count);
            Assert.AreEqual(1, store.Count);
        }

        [Test]
        public void FileStore_IndependentEventAndDiagnosticWriters_DrainAndReopen()
        {
            // Exercise the two independent stores created by the Player provider.
            for (int i = 0; i < 4; i++)
            {
                using var events = OpenStore("events");
                using var diagnostics = OpenStore("diagnostics");
                Assert.That(events.Count, Is.EqualTo(i));
                Assert.That(diagnostics.Count, Is.EqualTo(i));
                Assert.That(events.Enqueue(V2Id((char)('a' + i)), "{}", durable: false), Is.True);
                Assert.That(diagnostics.Enqueue(V2Id((char)('a' + i)), "{}", durable: true), Is.True);
                // No explicit flush. A wake sent before the writer waits must survive.
                events.Dispose();
                events.Dispose();
                Assert.That(events.Enqueue(V2Id('e'), "{}", durable: false), Is.False);
            }

            using var reopenedEvents = OpenStore("events");
            using var reopenedDiagnostics = OpenStore("diagnostics");
            Assert.That(reopenedEvents.Count, Is.EqualTo(4));
            Assert.That(reopenedDiagnostics.Count, Is.EqualTo(4));
        }

        [Test]
        public void FileStore_ConcurrentDurableWaiters_OnlyCompleteAfterTheirOwnIo()
        {
            using var entered = new ManualResetEvent(false);
            using var release = new ManualResetEvent(false);
            using var store = OpenStore("concurrent");
            store.DurableWaitTimeoutMs = 10000;
            int writes = 0;
            store.TestSegmentWriteHook = (stream, bytes) =>
            {
                if (Interlocked.Increment(ref writes) == 1)
                {
                    entered.Set();
                    if (!release.WaitOne(10000)) throw new IOException("Gate timeout");
                }
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            };

            var first = Task.Run(() => store.Enqueue(V2Id('1'), "{}", true));
            try
            {
                Assert.IsTrue(entered.WaitOne(4000));
                var second = Task.Run(() => store.Enqueue(V2Id('2'), "{}", true));
                Assert.IsTrue(SpinWait.SpinUntil(() => store.Count == 2, 4000));
                Assert.That(first.IsCompleted, Is.False, "A pulse for another request cannot complete this append.");
                Assert.That(second.IsCompleted, Is.False);
                release.Set();
                Assert.IsTrue(Task.WaitAll(new Task[] { first, second }, 6000));
                Assert.IsTrue(first.Result && second.Result);
                Assert.AreEqual(2, writes, "A wake sent while the writer was busy must survive.");
            }
            finally { release.Set(); }

            var batch = store.PeekBatch(10, 4096);
            Assert.AreEqual(2, batch.Count);
            Assert.IsTrue(store.TryQuarantine(batch[1].SequenceId, 400, "test"));
            store.MarkAcknowledged(new[] { batch[0].SequenceId });
            store.FlushPersistence();
            store.Dispose();
            using var reopened = OpenStore("concurrent");
            Assert.AreEqual(0, reopened.Count);
            StringAssert.Contains(V2Id('2'), reopened.GetQuarantineSnapshot());
        }

        [Test]
        public void FileStore_QueuedTimeout_DoesNotWriteAfterBlockedWriterResumes()
        {
            using var entered = new ManualResetEvent(false);
            using var release = new ManualResetEvent(false);
            using var store = OpenStore("pending_timeout");
            store.TestSegmentWriteHook = (stream, bytes) =>
            {
                entered.Set();
                if (!release.WaitOne(10000)) throw new IOException("Gate timeout");
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            };
            Assert.IsTrue(store.Enqueue(V2Id('b'), "{\"keep\":1}", false));
            try
            {
                Assert.IsTrue(entered.WaitOne(5000), "A lone buffered event must flush even without a pulse.");
                store.DurableWaitTimeoutMs = 100;
                Assert.IsFalse(store.Enqueue(V2Id('d'), "{\"late\":1}", true));
                Assert.AreEqual(1, store.Count);
            }
            finally { release.Set(); }

            store.FlushPersistence();
            store.Dispose();
            using var reopened = OpenStore("pending_timeout");
            CollectionAssert.AreEqual(new[] { "{\"keep\":1}" }, reopened.GetPendingJsonSnapshot());
        }

        [Test]
        public void FileStore_RecoversFromCrashTailTruncationAndMidSegmentCorruption()
        {
            string dir = Path.Combine(_tempDir, "crash_recovery");
            var store = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            Assert.IsTrue(store.Enqueue(V2Id('1'), "{\"event_id\":\"" + V2Id('1') + "\",\"ok\":1}", true));
            Assert.IsTrue(store.Enqueue(V2Id('2'), "{\"event_id\":\"" + V2Id('2') + "\",\"ok\":2}", true));
            store.Dispose();

            string seg = Directory.GetFiles(dir, "seg_*.jsonl")[0];
            string existing = File.ReadAllText(seg, Encoding.UTF8);
            // Inject a corrupted middle line AND an unterminated trailing half-write line.
            string corrupted = existing + "deadbeef\t99\tD\tPOB:bad\t{\"corrupt\":true}\n" + "00000000\t100\tD\tHALF_WRITTEN";
            File.WriteAllText(seg, corrupted, Encoding.UTF8);

            var recovered = OpenStore("crash_recovery");
            Assert.AreEqual(2, recovered.Count);
            Assert.GreaterOrEqual(recovered.Stats.CorruptRecordsRecovered, 2);
            StringAssert.Contains("\"ok\":1", recovered.GetPendingJsonSnapshot()[0]);
            StringAssert.Contains("\"ok\":2", recovered.GetPendingJsonSnapshot()[1]);
        }

        [Test]
        public void BatchTransport_PersistsSparseAck_HonorsRetryAfterFloorAndFullJitter()
        {
            var store = OpenStore("sparse_ack");
            string id0 = V2Id('a'), id1 = V2Id('b'), id2 = V2Id('c');
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\",\"idx\":0}", true));
            Assert.IsTrue(store.Enqueue(id1, "{\"event_id\":\"" + id1 + "\",\"idx\":1}", true));
            Assert.IsTrue(store.Enqueue(id2, "{\"event_id\":\"" + id2 + "\",\"idx\":2}", true));

            double fakeNow = 100.0;
            var fixedUtc = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
            string partialBody =
                "{\"schema_version\":2,\"ok\":false,\"accepted\":2,\"duplicates\":0,\"rejected\":1,\"total\":3,\"results\":["
                + "{\"index\":0,\"event_id\":\"" + id0 + "\",\"status\":\"accepted\",\"http_status\":200},"
                + "{\"index\":1,\"event_id\":\"" + id1 + "\",\"status\":\"rate_limited\",\"http_status\":429,\"retry_after_seconds\":25},"
                + "{\"index\":2,\"event_id\":\"" + id2 + "\",\"status\":\"duplicate\",\"http_status\":200}]}";

            var http = new FakeHttpClient(new BatchHttpResult(false, 200, partialBody, null, false));
            var transport = new BatchEventTransport(
                "https://analytics.example.test",
                "app-secret-1234",
                "POB",
                store,
                httpClient: http,
                nowSeconds: () => fakeNow,
                utcNow: () => fixedUtc,
                nextRandomUnit: () => 0.0); // Even with RNG=0, delay must NEVER beat Retry-After=25s!

            int batches = transport.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.AreEqual(1, batches);
            Assert.AreEqual(1, store.Count);
            Assert.AreEqual(125.0, transport.NotBeforeSeconds, 0.001);
            Assert.AreEqual("app-secret-1234", http.CapturedRequests[0].Secret);

            // Reload from disk: sparse ACK must persist (only id1 remains pending!).
            store.Dispose();
            var reloaded = OpenStore("sparse_ack");
            Assert.AreEqual(1, reloaded.Count);
            StringAssert.Contains(id1, reloaded.GetPendingJsonSnapshot()[0]);

            // Verify HTTP-date Retry-After parsing too.
            double parsedDate = BatchEventTransport.ParseRetryAfterSeconds("Fri, 18 Dec 2026 12:00:42 GMT", fixedUtc);
            Assert.AreEqual(42.0, parsedDate, 0.001);
        }

        [Test]
        public void BatchTransport_AuthFailurePausesWithoutDropping_AndHtml200IsNeverAck()
        {
            var store = OpenStore("auth_and_html");
            string id0 = V2Id('d');
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\"}", true));

            double now = 50.0;
            var htmlHttp = new FakeHttpClient(new BatchHttpResult(false, 200, "<html>Just a moment...</html>", null, isHtml: true));
            var tHtml = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store, htmlHttp, nowSeconds: () => now, nextRandomUnit: () => 0.5);
            tHtml.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.AreEqual(1, store.Count, "Cloudflare HTML 200 challenge must never ACK events.");

            var authHttp = new FakeHttpClient(new BatchHttpResult(false, 401, "{\"detail\":\"unauthorized\"}", null, false));
            var tAuth = new BatchEventTransport("https://analytics.example.test", "bad-sec", "POB", store, authHttp, nowSeconds: () => now, nextRandomUnit: () => 0.5);
            tAuth.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.IsTrue(tAuth.IsAuthPaused);
            Assert.GreaterOrEqual(tAuth.NotBeforeSeconds, now + BatchEventTransport.AuthFailureMinPauseSeconds);
            Assert.AreEqual(1, store.Count, "401/403 must retain queued events.");
        }

        [Test]
        public void BatchTransport_413BisectsBatchAndQuarantinesOversizedSingleton()
        {
            var store = OpenStore("bisect_413");
            string id0 = V2Id('1'), id1 = V2Id('2');
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\",\"big\":true}", true));
            Assert.IsTrue(store.Enqueue(id1, "{\"event_id\":\"" + id1 + "\",\"ok\":true}", true));

            // 1st call (2 items) -> 413; 2nd call (bisected 1 item = id0) -> 413 (quarantined); 3rd call (1 item = id1) -> 200 OK!
            var http = new FakeHttpClient(
                new BatchHttpResult(false, 413, "{\"detail\":\"too large\"}", null, false),
                new BatchHttpResult(false, 413, "{\"detail\":\"too large\"}", null, false),
                new BatchHttpResult(false, 200,
                    "{\"schema_version\":2,\"ok\":true,\"accepted\":1,\"duplicates\":0,\"rejected\":0,\"total\":1,"
                    + "\"results\":[{\"index\":0,\"event_id\":\"" + id1 + "\",\"status\":\"accepted\",\"http_status\":200}]}",
                    null, false));

            var transport = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store, http, nowSeconds: () => 10.0);
            int runs = transport.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.AreEqual(3, runs);
            Assert.AreEqual(0, store.Count);
            Assert.AreEqual(1, store.Stats.QuarantinedPermanent);
            StringAssert.Contains(id0, store.GetQuarantineSnapshot());
        }

        [Test]
        public void BatchTransport_RejectsIncompleteOrMismatchedResponse_AndCompressesLargeBatchesWithGzip()
        {
            var store = OpenStore("malformed_and_gzip");
            string id0 = V2Id('e'), id1 = V2Id('f');
            string bigPad = new string('z', 400);
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\",\"pad\":\"" + bigPad + "\"}", true));
            Assert.IsTrue(store.Enqueue(id1, "{\"event_id\":\"" + id1 + "\",\"pad\":\"" + bigPad + "\"}", true));

            // Response missing index 1 -> MUST NOT acknowledge anything.
            string incomplete =
                "{\"schema_version\":2,\"ok\":true,\"accepted\":1,\"duplicates\":0,\"rejected\":0,\"total\":2,"
                + "\"results\":[{\"index\":0,\"event_id\":\"" + id0 + "\",\"status\":\"accepted\",\"http_status\":200}]}";
            var http = new FakeHttpClient(new BatchHttpResult(false, 200, incomplete, null, false));
            var transport = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store, http, nowSeconds: () => 1.0);
            transport.FlushOnceAsyncForTests().GetAwaiter().GetResult();

            Assert.AreEqual(2, store.Count);
            Assert.IsTrue(http.CapturedRequests[0].IsGzipped);
            using var ms = new MemoryStream(http.CapturedRequests[0].BodyBytes);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            using var sr = new StreamReader(gz, Encoding.UTF8);
            string decompressed = sr.ReadToEnd();
            StringAssert.Contains("\"schema_version\":2", decompressed);
            StringAssert.Contains(id0, decompressed);
            StringAssert.Contains(id1, decompressed);
        }

        [Test]
        public void MemoryOnlyStoreAndJsonWriter_EnforceLossyFlagAndLoneSurrogateSafety()
        {
            var mem = new MemoryOnlyEventStore(maxEvents: 2, maxBytes: 4096);
            Assert.IsTrue(mem.IsLossyMemoryOnly);
            Assert.IsTrue(mem.Enqueue(V2Id('9'), "{\"ok\":1}", true));
            Assert.AreEqual(1, mem.Count);

            var sb = new StringBuilder();
            AnalyticsJsonWriter.AppendValue(sb, new Dictionary<string, object>
            {
                ["nan"] = float.NaN,
                ["inf"] = double.NegativeInfinity,
                ["surrogate"] = "hi\uD800world"
            });
            string json = sb.ToString();
            StringAssert.Contains("\"nan\":null", json);
            StringAssert.Contains("\"inf\":null", json);
            StringAssert.Contains("hi\uFFFDworld", json);
        }

        [Test]
        public void FileStore_SeqHwmAndStaleAckNeverDeleteNewEventsAfterLastSegmentCrash()
        {
            string dir = Path.Combine(_tempDir, "stale_ack_hwm");
            var store1 = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            Assert.IsTrue(store1.Enqueue(V2Id('1'), "{\"event_id\":\"" + V2Id('1') + "\",\"n\":1}", true));
            var batch1 = store1.PeekBatch(10, 65536);
            Assert.AreEqual(1, batch1.Count);
            long seq1 = batch1[0].SequenceId;
            store1.MarkAcknowledged(new[] { seq1 });
            store1.FlushPersistence();
            store1.Dispose();

            // Simulate crash right after last segment deletion, BEFORE acked.log was compacted:
            // inject a stale valid CRC ack line for seq1 alongside seq_hwm.txt.
            File.WriteAllText(Path.Combine(dir, "acked.log"), FileEventQueueStore.FormatAckLine(seq1), new UTF8Encoding(false));

            var store2 = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            Assert.IsTrue(store2.Enqueue(V2Id('2'), "{\"event_id\":\"" + V2Id('2') + "\",\"n\":2}", true));
            var batch2 = store2.PeekBatch(10, 65536);
            Assert.AreEqual(1, batch2.Count);
            Assert.Greater(batch2[0].SequenceId, seq1, "New event must never reuse deleted sequence ID.");
            store2.Dispose();

            // Re-open again: the newly written event must survive intact!
            var store3 = OpenStore("stale_ack_hwm");
            Assert.AreEqual(1, store3.Count);
            StringAssert.Contains("\"n\":2", store3.GetPendingJsonSnapshot()[0]);
        }

        [Test]
        public void FileStore_HalfWrittenAckLogLineIsTruncatedAndIgnored()
        {
            string dir = Path.Combine(_tempDir, "half_ack");
            var store1 = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            Assert.IsTrue(store1.Enqueue(V2Id('1'), "{\"event_id\":\"" + V2Id('1') + "\",\"n\":1}", true));
            Assert.IsTrue(store1.Enqueue(V2Id('2'), "{\"event_id\":\"" + V2Id('2') + "\",\"n\":2}", true));
            store1.Dispose();

            // Simulate mid-write crash on acked.log (no trailing newline, partial digits).
            File.WriteAllBytes(Path.Combine(dir, "acked.log"), Encoding.UTF8.GetBytes("1"));

            var recovered = OpenStore("half_ack");
            Assert.AreEqual(2, recovered.Count, "Half-written acked.log line must never acknowledge event #1.");
            Assert.GreaterOrEqual(recovered.Stats.CorruptRecordsRecovered, 1);
        }

        [Test]
        public void FileStore_PartialAppendIoExceptionRollsBackAndPreservesNextDurableEvent()
        {
            string dir = Path.Combine(_tempDir, "partial_append_io");
            var store = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            Assert.IsTrue(store.Enqueue(V2Id('1'), "{\"event_id\":\"" + V2Id('1') + "\",\"n\":1}", true));

            // Inject partial write + IOException on event #2.
            store.TestSegmentWriteHook = (fs, payload) =>
            {
                fs.Write(payload, 0, Math.Min(12, payload.Length));
                fs.Flush(true);
                throw new IOException("Simulated disk full mid-append");
            };
            Assert.IsFalse(store.Enqueue(V2Id('2'), "{\"event_id\":\"" + V2Id('2') + "\",\"n\":2}", true));

            // Clear fault: event #3 must land cleanly and BOTH #1 and #3 survive restart!
            store.TestSegmentWriteHook = null;
            Assert.IsTrue(store.Enqueue(V2Id('3'), "{\"event_id\":\"" + V2Id('3') + "\",\"n\":3}", true));
            store.Dispose();

            var reloaded = OpenStore("partial_append_io");
            Assert.AreEqual(2, reloaded.Count);
            string[] snap = reloaded.GetPendingJsonSnapshot();
            StringAssert.Contains("\"n\":1", snap[0]);
            StringAssert.Contains("\"n\":3", snap[1]);
        }

        [Test]
        public void FileStore_RejectsConcurrentSecondInstanceOnSameDirectory()
        {
            string dir = Path.Combine(_tempDir, "dir_lock");
            var first = new FileEventQueueStore(dir, minFreeDiskBytes: 0);
            try
            {
                Assert.Throws<IOException>(() => new FileEventQueueStore(dir, minFreeDiskBytes: 0));
            }
            finally
            {
                first.Dispose();
            }

            var second = OpenStore("dir_lock");
            Assert.AreEqual(0, second.Count);
        }

        [Test]
        public void Stores_AtomicEvictionAvoidsPartialDropAndDiskDesync_AndClearEpochBlocksResurrection()
        {
            // 1) MemoryOnlyEventStore: never partially evict buffered events if durable still won't fit.
            var mem = new MemoryOnlyEventStore(maxEvents: 4, maxBytes: 120);
            string b1 = "{\"b\":1,\"p\":\"" + new string('x', 20) + "\"}"; // ~36B
            string d1 = "{\"d\":1,\"p\":\"" + new string('y', 60) + "\"}"; // ~76B
            string dBig = "{\"d\":2,\"p\":\"" + new string('z', 60) + "\"}"; // ~76B (76+76 > 120 even without b1!)
            Assert.IsTrue(mem.Enqueue(V2Id('1'), b1, durable: false));
            Assert.IsTrue(mem.Enqueue(V2Id('2'), d1, durable: true));
            Assert.IsFalse(mem.Enqueue(V2Id('3'), dBig, durable: true));
            Assert.AreEqual(2, mem.Count, "Failed durable enqueue must NOT partially evict buffered item.");

            // 2) FileEventQueueStore: failed durable append after evicting buffered item must NOT ACK buffered item on disk!
            string dir = Path.Combine(_tempDir, "evict_rollback");
            var fstore = new FileEventQueueStore(dir, maxEvents: 1, maxBytes: 4096, minFreeDiskBytes: 0);
            Assert.IsTrue(fstore.Enqueue(V2Id('a'), "{\"buffered\":true}", durable: false));
            fstore.FlushPersistence();

            fstore.TestSegmentWriteHook = (_, __) => throw new IOException("Simulated write fail on replacement");
            Assert.IsFalse(fstore.Enqueue(V2Id('b'), "{\"durable\":true}", durable: true));
            fstore.TestSegmentWriteHook = null;
            Assert.AreEqual(1, fstore.Count);
            fstore.Dispose();

            var fReload = OpenStore("evict_rollback");
            Assert.AreEqual(1, fReload.Count, "Evicted buffered item must survive on disk when replacement durable write fails.");
            StringAssert.Contains("\"buffered\":true", fReload.GetPendingJsonSnapshot()[0]);

            // 3) Clear() during blocked durable append must NEVER resurrect pre-clear buffered events!
            string clearDir = Path.Combine(_tempDir, "clear_epoch");
            var cstore = new FileEventQueueStore(clearDir, maxEvents: 1, maxBytes: 4096, minFreeDiskBytes: 0);
            cstore.DurableWaitTimeoutMs = 200;
            Assert.IsTrue(cstore.Enqueue(V2Id('c'), "{\"pre_clear\":true}", durable: false));
            cstore.FlushPersistence();

            using var enteredWrite = new ManualResetEventSlim(false);
            using var releaseWrite = new ManualResetEventSlim(false);
            cstore.TestSegmentWriteHook = (_, __) =>
            {
                enteredWrite.Set();
                releaseWrite.Wait(2000);
                throw new IOException("Delayed failure after Clear");
            };

            Task<bool> durableTask = Task.Run(() => cstore.Enqueue(V2Id('d'), "{\"durable_race\":true}", durable: true));
            Assert.IsTrue(enteredWrite.Wait(2000));
            cstore.Clear();
            releaseWrite.Set();
            Assert.IsFalse(durableTask.GetAwaiter().GetResult());
            Assert.AreEqual(0, cstore.Count, "Rollback after Clear() must NOT resurrect pre-clear items.");
            cstore.Dispose();
        }

        [Test]
        public void BatchTransport_StrictResponseValidationBlocksSpoofed400DuplicateKeysLeadingZeros()
        {
            var store = OpenStore("strict_resp");
            string id0 = V2Id('a');
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\"}", true));

            // 1) HTTP 400 returning structured v2 body with ANOTHER event's ID -> MUST NOT quarantine id0!
            string mismatched400 =
                "{\"schema_version\":2,\"ok\":false,\"total\":1,\"results\":["
                + "{\"index\":0,\"event_id\":\"" + V2Id('z') + "\",\"status\":\"invalid\",\"http_status\":400}]}";
            var t1 = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store,
                new FakeHttpClient(new BatchHttpResult(false, 400, mismatched400, null, false)), nowSeconds: () => 10.0);
            t1.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.AreEqual(1, store.Count, "Mismatched structured 400 must never quarantine event.");
            Assert.AreEqual(0, store.Stats.QuarantinedPermanent);

            // 2) Non-string event_id, duplicate keys, and leading zero `00` must all fail strict parse & NOT quarantine!
            string[] badStructured =
            {
                "{\"schema_version\":2,\"ok\":false,\"total\":1,\"results\":[{\"index\":0,\"event_id\":123,\"status\":\"invalid\",\"http_status\":400}]}",
                "{\"schema_version\":2,\"ok\":true,\"total\":1,\"results\":[{\"index\":0,\"index\":0,\"event_id\":\"" + id0 + "\",\"status\":\"accepted\",\"http_status\":200}]}",
                "{\"schema_version\":2,\"ok\":true,\"total\":1,\"results\":[{\"index\":00,\"event_id\":\"" + id0 + "\",\"status\":\"accepted\",\"http_status\":200}]}"
            };
            foreach (string body in badStructured)
            {
                Assert.AreEqual(BatchResponseParseStatus.MalformedStructured, AnalyticsJsonWriter.ParseV2BatchResponse(body, out _));
                var tBad = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store,
                    new FakeHttpClient(new BatchHttpResult(false, 400, body, null, false)), nowSeconds: () => 20.0);
                tBad.FlushOnceAsyncForTests().GetAwaiter().GetResult();
                Assert.AreEqual(1, store.Count);
                Assert.AreEqual(0, store.Stats.QuarantinedPermanent);
            }
        }

        [Test]
        public void BatchTransport_Html401And413AndRetryAfterOver300sAndDisposeCancellation()
        {
            var store = OpenStore("html_retry_dispose");
            string id0 = V2Id('1'), id1 = V2Id('2');
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\"}", true));
            Assert.IsTrue(store.Enqueue(id1, "{\"event_id\":\"" + id1 + "\"}", true));

            double now = 100.0;

            // 1) HTML 401 must still trigger AuthPaused + >=60s backoff.
            var tHtml401 = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store,
                new FakeHttpClient(new BatchHttpResult(false, 401, "<html>401 Unauthorized</html>", null, isHtml: true)),
                nowSeconds: () => now, nextRandomUnit: () => 0.0);
            tHtml401.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.IsTrue(tHtml401.IsAuthPaused);
            Assert.GreaterOrEqual(tHtml401.NotBeforeSeconds, now + BatchEventTransport.AuthFailureMinPauseSeconds);

            // 2) Retry-After: 600 must NOT be truncated to 300s!
            var tRetry600 = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store,
                new FakeHttpClient(new BatchHttpResult(false, 429, "{\"detail\":\"busy\"}", "600", isHtml: false)),
                nowSeconds: () => now, nextRandomUnit: () => 0.0);
            tRetry600.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.AreEqual(now + 600.0, tRetry600.NotBeforeSeconds, 0.001);

            // 3) HTML 413 must still bisect batch and quarantine oversized singleton!
            var html413Http = new FakeHttpClient(
                new BatchHttpResult(false, 413, "<html>413 Request Entity Too Large</html>", null, isHtml: true),
                new BatchHttpResult(false, 413, "<html>413 Request Entity Too Large</html>", null, isHtml: true),
                new BatchHttpResult(false, 200,
                    "{\"schema_version\":2,\"ok\":true,\"total\":1,\"results\":[{\"index\":0,\"event_id\":\"" + id1 + "\",\"status\":\"accepted\",\"http_status\":200}]}",
                    null, isHtml: false));
            var tHtml413 = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store,
                html413Http, nowSeconds: () => now);
            Assert.AreEqual(3, tHtml413.FlushOnceAsyncForTests().GetAwaiter().GetResult());
            Assert.AreEqual(0, store.Count);
            Assert.AreEqual(1, store.Stats.QuarantinedPermanent);

            // 4) Disposing transport while SendAsync is in-flight cancels delivery and NEVER mutates store!
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\"}", true));
            var gate = new TaskCompletionSource<BatchHttpResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowHttp = new GatedHttpClient(gate);
            var tDispose = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store, slowHttp, nowSeconds: () => now);
            Task<int> inFlight = tDispose.FlushOnceAsyncForTests();
            Assert.IsTrue(slowHttp.Started.Wait(2000));
            tDispose.Dispose();
            gate.TrySetResult(new BatchHttpResult(false, 200,
                "{\"schema_version\":2,\"ok\":true,\"total\":1,\"results\":[{\"index\":0,\"event_id\":\"" + id0 + "\",\"status\":\"accepted\",\"http_status\":200}]}",
                null, false));
            inFlight.GetAwaiter().GetResult();
            Assert.IsTrue(slowHttp.SawCancellation, "Dispose() must cancel in-flight HTTP request token.");
            Assert.AreEqual(1, store.Count, "Post-dispose HTTP completion must never ACK or mutate store.");
        }

        [Test]
        public void ZgsServerProvider_InvalidConstructorInputs_DoesNotLeakFileStoreLock()
        {
            using var empty = new EmptyEditorStores();
            string uniqueApp = empty.AppId;
            Assert.Throws<ArgumentException>(() => new ZGSServerProvider("", "sec-1234", uniqueApp, useMemoryOnlyStore: false));
            Assert.Throws<ArgumentException>(() => new ZGSServerProvider("   ", "sec-1234", uniqueApp, useMemoryOnlyStore: false));
            // Same process retrying with a valid URL must acquire the file queue lock cleanly (no leaked thread/lock).
            using var provider = new ZGSServerProvider("https://analytics.example.test", "sec-1234", uniqueApp, useMemoryOnlyStore: false);
            Assert.AreEqual(uniqueApp, provider.CanonicalAppId);

            // Internal constructor with ownsStores=true must also dispose passed stores when validation fails.
            string ownedSubdir = "owned_fail_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var ownedEventStore = OpenStore(ownedSubdir + "_ev");
            var ownedDiagStore = OpenStore(ownedSubdir + "_dg");
            Assert.Throws<ArgumentException>(() => new ZGSServerProvider("", "sec-1234", "POB", ownedEventStore, ownedDiagStore, ownsStores: true));
            // Re-opening both directories immediately proves the failed internal ctor disposed both owned stores.
            var reopenedEv = OpenStore(ownedSubdir + "_ev");
            var reopenedDg = OpenStore(ownedSubdir + "_dg");
            Assert.AreEqual(0, reopenedEv.Count);
            Assert.AreEqual(0, reopenedDg.Count);
        }

        [Test]
        public void BatchTransport_Http413WithRetryAfter_HonorsServerWaitBeforeSplitOrQuarantine()
        {
            var store = OpenStore("http413_retry_after");
            string id0 = V2Id('3'), id1 = V2Id('4');
            Assert.IsTrue(store.Enqueue(id0, "{\"event_id\":\"" + id0 + "\"}", true));
            Assert.IsTrue(store.Enqueue(id1, "{\"event_id\":\"" + id1 + "\"}", true));

            double now = 500.0;
            var httpMulti = new FakeHttpClient(new BatchHttpResult(false, 413, "", "15", false));
            using (var transport = new BatchEventTransport("https://analytics.example.test", "sec", "POB", store, httpMulti, nowSeconds: () => now, nextRandomUnit: () => 0.0))
            {
                int sent = transport.FlushOnceAsyncForTests().GetAwaiter().GetResult();
                Assert.AreEqual(1, sent, "HTTP 413 with Retry-After must pause instead of immediately re-sending split batch.");
                Assert.AreEqual(1, transport.EffectiveBatchCap, "Batch cap still halves for next attempt after Retry-After.");
                Assert.AreEqual(515.0, transport.NotBeforeSeconds, 0.001);
                Assert.AreEqual(2, store.Count);
            }

            // Single event receiving HTTP 413 with Retry-After must pause rather than immediately quarantining.
            var singleStore = OpenStore("http413_single_retry_after");
            Assert.IsTrue(singleStore.Enqueue(id0, "{\"event_id\":\"" + id0 + "\"}", true));
            var httpSingle = new FakeHttpClient(new BatchHttpResult(false, 413, "", "20", false));
            using (var transport = new BatchEventTransport("https://analytics.example.test", "sec", "POB", singleStore, httpSingle, nowSeconds: () => now, nextRandomUnit: () => 0.0))
            {
                int sent = transport.FlushOnceAsyncForTests().GetAwaiter().GetResult();
                Assert.AreEqual(1, sent);
                Assert.AreEqual(520.0, transport.NotBeforeSeconds, 0.001);
                Assert.AreEqual(1, singleStore.Count, "Single event must be retained while honoring HTTP 413 Retry-After.");
            }
        }

        private sealed class GatedHttpClient : IEventBatchHttpClient
        {
            private readonly TaskCompletionSource<BatchHttpResult> _tcs;
            public ManualResetEventSlim Started { get; } = new(false);
            public bool SawCancellation { get; private set; }

            public GatedHttpClient(TaskCompletionSource<BatchHttpResult> tcs) => _tcs = tcs;

            public async Task<BatchHttpResult> SendAsync(BatchHttpRequest request, CancellationToken cancellationToken = default)
            {
                Started.Set();
                using (cancellationToken.Register(() => SawCancellation = true))
                {
                    return await _tcs.Task.ConfigureAwait(false);
                }
            }
        }

        private sealed class FakeHttpClient : IEventBatchHttpClient
        {
            private readonly Queue<BatchHttpResult> _responses;
            public List<BatchHttpRequest> CapturedRequests { get; } = new();

            public FakeHttpClient(params BatchHttpResult[] responses)
            {
                _responses = new Queue<BatchHttpResult>(responses);
            }

            public Task<BatchHttpResult> SendAsync(BatchHttpRequest request, CancellationToken cancellationToken = default)
            {
                CapturedRequests.Add(request);
                BatchHttpResult next = _responses.Count > 0
                    ? _responses.Dequeue()
                    : new BatchHttpResult(true, 0, null, null, false);
                return Task.FromResult(next);
            }
        }
    }
}
