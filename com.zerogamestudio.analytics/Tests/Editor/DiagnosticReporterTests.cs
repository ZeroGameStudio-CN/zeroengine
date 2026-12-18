using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ZGS.Analytics.Tests.Editor
{
    // Core contract: explicit diagnostics, immutable event identity and durable v2 delivery.
    public sealed class DiagnosticReporterTests
    {
        private string _tempDir;
        private FileEventQueueStore _store;
        private ZGSServerProvider _provider;
        private readonly List<IDisposable> _disposables = new();

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "zgs_diagnostic_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _store = CreateStore("main", 32);
            AnalyticsService.ResetForTests();
            _provider = new ZGSServerProvider("https://example.invalid", "fixture", "FIXTURE", _store);
            AnalyticsService.AddProvider(_provider);
        }

        [TearDown]
        public void TearDown()
        {
            AnalyticsService.ResetForTests();
            for (int i = _disposables.Count - 1; i >= 0; i--)
            {
                try { _disposables[i].Dispose(); } catch { }
            }
            _disposables.Clear();
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        private FileEventQueueStore CreateStore(string name, int maxEvents = 32)
        {
            var s = new FileEventQueueStore(Path.Combine(_tempDir, name), maxEvents: maxEvents, minFreeDiskBytes: 0);
            _disposables.Add(s);
            return s;
        }

        private static DiagnosticReport Report() => new()
        {
            IncidentId = "11111111111111111111111111111111",
            Kind = "entity-resource",
            Revision = 0,
            Fingerprint = "entity-resource.load.failed",
            OccurredAtUnixMs = 1793318400000,
            SnapshotJson = "{\"schema\":1,\"stage\":\"load.failed\",\"path\":\"合成现场\"}",
            Context = new Dictionary<string, object> { ["room"] = "fixture-room", ["integrity"] = "pending" }
        };

        [Test]
        public void TryReport_PersistsSummaryAndSnapshotInSameV2Envelope()
        {
            var report = Report();
            var result = DiagnosticReporter.TryReport(report);
            Assert.That(result.AcceptedLocally, Is.True);
            Assert.That(result.EventId, Is.EqualTo("diag." + report.IncidentId + ".0"));
            _store.Dispose();

            var reloaded = CreateStore("main", 32);
            string persisted = reloaded.GetPendingJsonSnapshot()[0];
            StringAssert.Contains("\"schema_version\":2", persisted);
            StringAssert.Contains("\"app_id\":\"FIXTURE\"", persisted);
            StringAssert.Contains("\"event\":\"diagnostic_incident\"", persisted);
            StringAssert.Contains("\"diagnostic_id\":\"" + report.IncidentId + "\"", persisted);
            StringAssert.Contains("snapshot_sha256", persisted);
            StringAssert.Contains("\"snapshot_encoding\":\"gzip-base64\"", persisted);
            Assert.That(reloaded.GetDurabilitySnapshot(), Is.EqualTo(new[] { true }));
        }

        [Test]
        public void DecodeSnapshot_RoundTripsUnicodeAndRejectsCorruption()
        {
            var capture = new CaptureProvider();
            AnalyticsService.ResetForTests();
            AnalyticsService.AddProvider(capture);
            var report = Report();
            Assert.That(DiagnosticReporter.TryReport(report).AcceptedLocally, Is.True);
            string data = (string)capture.Data["snapshot_data"], hash = (string)capture.Data["snapshot_sha256"];
            Assert.That(DiagnosticReporter.TryDecodeSnapshot(data, hash, out string decoded), Is.True);
            Assert.That(decoded, Is.EqualTo(report.SnapshotJson));
            Assert.That(DiagnosticReporter.TryDecodeSnapshot(data, new string('0', 64), out _), Is.False);
            Assert.That(DiagnosticReporter.TryDecodeSnapshot("not-base64", hash, out _), Is.False);
        }

        private sealed class CaptureProvider : IAnalyticsEnqueueProvider
        {
            public Dictionary<string, object> Data;
            public bool TryLogEvent(string name, Dictionary<string, object> data, AnalyticsEventOptions options) { Data = data; return true; }
            public void Initialize(string id) { }
            public void LogEvent(string name, Dictionary<string, object> data = null) { }
            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string name) { }
            public void LogError(string error, string stack) { }
        }

        [Test]
        public void TryReport_DuplicateIsIdempotent_ChangedSnapshotConflicts()
        {
            var report = Report();
            Assert.That(DiagnosticReporter.TryReport(report).AcceptedLocally, Is.True);
            Assert.That(DiagnosticReporter.TryReport(report).Duplicate, Is.True);
            report.SnapshotJson = "{\"changed\":true}";
            Assert.That(DiagnosticReporter.TryReport(report).Failure, Is.EqualTo(DiagnosticSubmissionFailure.IdentityConflict));
            Assert.That(_store.Count, Is.EqualTo(1));
        }

        [Test]
        public void TryReport_CompletedVerificationKeepsIncidentAndHasDistinctEvent()
        {
            var report = Report();
            var initial = DiagnosticReporter.TryReport(report);
            report.Revision = 1;
            report.Context["integrity"] = "verified";
            report.SnapshotJson = "{\"integrity\":\"verified\"}";
            var completed = DiagnosticReporter.TryReport(report);
            Assert.That(completed.AcceptedLocally, Is.True);
            Assert.That(completed.EventId, Is.Not.EqualTo(initial.EventId));
            Assert.That(_store.Count, Is.EqualTo(2));
        }

        [Test]
        public void TryReport_RejectsOversizeOrNonScalarContext_WithoutEnqueue()
        {
            var report = Report();
            report.SnapshotJson = "{\"data\":\"" + new string('x', DiagnosticReporter.MaximumSnapshotBytes) + "\"}";
            Assert.That(DiagnosticReporter.TryReport(report).Failure, Is.EqualTo(DiagnosticSubmissionFailure.SnapshotTooLarge));
            report = Report();
            report.Context["unsafe"] = new object();
            Assert.That(DiagnosticReporter.TryReport(report).Failure, Is.EqualTo(DiagnosticSubmissionFailure.InvalidReport));
            Assert.That(_store.Count, Is.Zero);
        }

        [Test]
        public void TryReport_RejectedQueueDoesNotConsumeIdentity()
        {
            var tiny = CreateStore("tiny", maxEvents: 1);
            AnalyticsService.ResetForTests();
            AnalyticsService.AddProvider(new ZGSServerProvider("https://example.invalid", "fixture", "FIXTURE", tiny));
            Assert.That(tiny.Enqueue("FIXTURE:" + new string('a', 32), "{}", true), Is.True);
            var report = Report();
            Assert.That(DiagnosticReporter.TryReport(report).Failure, Is.EqualTo(DiagnosticSubmissionFailure.QueueRejected));
            tiny.Clear();
            Assert.That(DiagnosticReporter.TryReport(report).AcceptedLocally, Is.True);
        }

        [Test]
        public void TryReport_UsesSeparateDiagnosticQueueAndRespectsSessionBudget()
        {
            var diagnostics = CreateStore("diagnostics", 32);
            AnalyticsService.ResetForTests();
            AnalyticsService.AddProvider(new ZGSServerProvider("https://example.invalid", "fixture", "FIXTURE", _store, diagnostics));
            for (int i = 0; i < 16; i++)
            {
                var report = Report();
                report.IncidentId = Guid.NewGuid().ToString("N");
                Assert.That(DiagnosticReporter.TryReport(report).AcceptedLocally, Is.True);
            }
            Assert.That(_store.Count, Is.Zero);
            Assert.That(diagnostics.Count, Is.EqualTo(16));
            Assert.That(DiagnosticReporter.TryReport(Report()).Failure, Is.EqualTo(DiagnosticSubmissionFailure.RateLimited));
        }

        [TestCase(400, true), TestCase(409, true), TestCase(413, true), TestCase(415, true), TestCase(422, true)]
        [TestCase(0, false), TestCase(401, false), TestCase(403, false), TestCase(404, false)]
        [TestCase(408, false), TestCase(429, false), TestCase(503, false)]
        public void Delivery_OnlyEventSpecificRejectionsArePermanent(int status, bool permanent)
            => Assert.That(BatchEventTransport.IsPermanentItemFailure(status), Is.EqualTo(permanent));

        [Test]
        public void Quarantine_EscapingOverBudgetStillPreservesRejectionDigest()
        {
            string json = "{\"event\":\"bad-fixture\",\"payload\":\"" + new string('\\', 32700) + "\"}";
            string eid = "FIXTURE:" + new string('b', 32);
            Assert.That(_store.Enqueue(eid, json, true), Is.True);
            EventQueueRecord rec = _store.PeekBatch(1, 1024 * 1024)[0];
            Assert.That(_store.TryQuarantine(rec.SequenceId, 413, "payload_too_large"), Is.True);
            string rejected = _store.GetQuarantineSnapshot();
            Assert.That(Encoding.UTF8.GetByteCount(rejected), Is.LessThanOrEqualTo(64 * 1024));
            StringAssert.Contains("\"payload_omitted\":true", rejected);
            StringAssert.Contains("\"sha256\":", rejected);
            _store.Dispose();
            Assert.That(CreateStore("main", 32).Count, Is.Zero);
        }

        [UnityTest, Timeout(30000)]
        public IEnumerator Delivery_ConnectionRefused_ReloadStore_RetryIdenticalV2BatchEnvelope()
        {
            Assert.That(DiagnosticReporter.TryReport(Report()).AcceptedLocally, Is.True);
            EventQueueRecord firstRec = _store.PeekBatch(1, 1024 * 1024)[0];
            string original = firstRec.EventJson;

            var portProbe = new TcpListener(IPAddress.Loopback, 0);
            portProbe.Start();
            int port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
            portProbe.Stop();

            string baseUrl = "http://127.0.0.1:" + port;
            var transport1 = new BatchEventTransport(baseUrl, "fixture", "FIXTURE", _store);
            yield return SendInEditMode(transport1.FlushCoroutine());
            Assert.That(_store.Count, Is.EqualTo(1), "Network failure must retain event.");

            _store.Dispose();
            var reloaded = CreateStore("main", 32);
            Assert.That(reloaded.GetPendingJsonSnapshot(), Is.EqualTo(new[] { original }));

            using var listener = new HttpListener();
            listener.Prefixes.Add(baseUrl + "/");
            listener.Start();
            string receivedSecret = null;
            string receivedPath = null;
            Task<string> receive = Task.Run(async () =>
            {
                var ctx = await listener.GetContextAsync();
                receivedSecret = ctx.Request.Headers["X-Analytics-Secret"];
                receivedPath = ctx.Request.Url.AbsolutePath;
                Stream stream = ctx.Request.InputStream;
                if (string.Equals(ctx.Request.Headers["Content-Encoding"], "gzip", StringComparison.OrdinalIgnoreCase))
                    stream = new GZipStream(stream, CompressionMode.Decompress);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string body = await reader.ReadToEndAsync();
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/json";
                string ack = "{\"schema_version\":2,\"ok\":true,\"accepted\":1,\"duplicates\":0,\"rejected\":0,\"total\":1,"
                    + "\"results\":[{\"index\":0,\"event_id\":\"" + firstRec.EventId + "\",\"status\":\"accepted\",\"http_status\":200}]}";
                byte[] bytes = Encoding.UTF8.GetBytes(ack);
                await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
                ctx.Response.Close();
                return body;
            });

            var transport2 = new BatchEventTransport(baseUrl, "fixture", "FIXTURE", reloaded);
            yield return SendInEditMode(transport2.FlushCoroutine());
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!receive.IsCompleted && DateTime.UtcNow < deadline)
                yield return null;
            Assert.That(receive.IsCompleted, Is.True);
            Assert.That(receivedPath, Is.EqualTo("/events/v2/batch"));
            Assert.That(receivedSecret, Is.EqualTo("fixture"));
            StringAssert.Contains(original, receive.Result);
            Assert.That(reloaded.Count, Is.Zero);
            reloaded.Dispose();
            Assert.That(CreateStore("main", 32).Count, Is.Zero);
        }

        private static IEnumerator SendInEditMode(IEnumerator routine)
        {
            try
            {
                while (routine.MoveNext())
                {
                    if (routine.Current is AsyncOperation operation)
                        while (!operation.isDone) yield return null;
                    else yield return null;
                }
            }
            finally { (routine as IDisposable)?.Dispose(); }
        }
    }
}
