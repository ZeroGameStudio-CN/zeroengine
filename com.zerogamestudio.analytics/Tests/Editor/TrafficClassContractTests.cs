using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace ZGS.Analytics.Tests.Editor
{
    [TestFixture]
    public sealed class TrafficClassContractTests
    {
        private const string ValidUuid = "12345678-90ab-cdef-1234-567890abcdef";
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "zgs_tc_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            TrafficClassRegistry.Clear();
            AnalyticsConfig.ServerUrl = "https://analytics.example.test";
            AnalyticsConfig.Secret = "event-secret-123456";
            AnalyticsConfig.UploadSecret = "prod-upload-secret-123456";
            AnalyticsConfig.CanaryUploadSecret = null;
            AnalyticsConfig.ArtifactUploadDomain = "prod";
        }

        [TearDown]
        public void TearDown()
        {
            TrafficClassRegistry.Clear();
            AnalyticsConfig.ServerUrl = null;
            AnalyticsConfig.Secret = null;
            AnalyticsConfig.UploadSecret = null;
            AnalyticsConfig.CanaryUploadSecret = null;
            AnalyticsConfig.ArtifactUploadDomain = "prod";
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        [Test]
        public void ValidationTraffic_AlwaysSetsIsEditorAndIsDebugRun_AndPropagatesHeaders()
        {
            TrafficClassRegistry.SetContext(TrafficClassContext.Validation(ValidUuid, steamBranch: "pobtest", source: "unit-test"));

            var store = new MemoryOnlyEventStore(64, 64 * 1024);
            var http = new CapturingHttpClient();
            using var provider = new ZGSServerProvider("https://analytics.example.test", "event-secret-123456", "POB", store, httpClient: http, storeChannel: "steam");

            bool ok = provider.TryLogEvent(
                "validation_probe",
                new Dictionary<string, object> { ["is_debug_run"] = false },
                new AnalyticsEventOptions("POB:" + new string('a', 32), 1735000000000L, true));
            Assert.IsTrue(ok);

            var batch = store.PeekBatch(10, 64 * 1024);
            Assert.AreEqual(1, batch.Count);
            string json = batch[0].EventJson;
            StringAssert.Contains("\"is_editor\":true", json);
            StringAssert.Contains("\"traffic_class\":\"validation\"", json);
            StringAssert.Contains("\"is_debug_run\":true", json);
            StringAssert.Contains($"\"validation_run_id\":\"{ValidUuid}\"", json);
            StringAssert.Contains("\"steam_branch\":\"pobtest\"", json);

            int batches = provider.EventTransport.FlushOnceAsyncForTests().GetAwaiter().GetResult();
            Assert.AreEqual(1, batches);
            Assert.AreEqual(1, http.Requests.Count);
            Assert.AreEqual("validation", http.Requests[0].TrafficClassHeader);
            Assert.AreEqual(ValidUuid, http.Requests[0].ValidationRunIdHeader);

            Assert.AreEqual("validation", AnalyticsBootstrap.QueuePartition(editor: false, debugBuild: false));
        }

        [Test]
        public void ValidationTraffic_WithInvalidUuid_FailsClosedOnEventsAndUploads()
        {
            TrafficClassRegistry.SetContext(TrafficClassContext.Validation("not-a-uuid"));

            var store = new MemoryOnlyEventStore(64, 64 * 1024);
            using var provider = new ZGSServerProvider("https://analytics.example.test", "event-secret-123456", "POB", store, storeChannel: "steam");
            bool accepted = provider.TryLogEvent(
                "validation_probe",
                new Dictionary<string, object>(),
                new AnalyticsEventOptions("POB:" + new string('b', 32), 1735000000000L, true));
            Assert.IsFalse(accepted, "Validation event without valid UUID validation_run_id must be rejected fail-closed.");
            Assert.AreEqual(0, store.Count);

            AnalyticsConfig.CanaryUploadSecret = "canary-secret-123456";
            Assert.IsFalse(AnalyticsConfig.IsEffectiveUploadConfigured);
            Assert.IsFalse(ArtifactUploadService.TryResolveUploadRouting(
                TrafficClassRegistry.ResolveCurrent(),
                out _, out _, out _, out string reason));
            Assert.AreEqual("validation_run_id_invalid", reason);
        }

        [Test]
        public void ValidationUpload_RequiresCanarySecret_NeverFallsBackToProdSecret()
        {
            TrafficClassRegistry.SetContext(TrafficClassContext.Validation(ValidUuid));
            AnalyticsConfig.UploadSecret = "prod-upload-secret-123456";
            AnalyticsConfig.CanaryUploadSecret = null;

            Assert.IsTrue(AnalyticsConfig.IsUploadConfigured);
            Assert.IsFalse(AnalyticsConfig.IsEffectiveUploadConfigured, "Validation traffic must never fall back to prod UploadSecret.");
            Assert.IsFalse(ArtifactUploadService.TryResolveUploadRouting(
                TrafficClassRegistry.ResolveCurrent(),
                out _, out _, out _, out string missingReason));
            Assert.AreEqual("validation_canary_secret_missing", missingReason);

            AnalyticsConfig.CanaryUploadSecret = "canary-secret-123456";
            Assert.IsTrue(AnalyticsConfig.IsEffectiveUploadConfigured);
            Assert.IsTrue(ArtifactUploadService.TryResolveUploadRouting(
                TrafficClassRegistry.ResolveCurrent(),
                out string domain, out string envOverride, out string routePrefix, out string okReason));
            Assert.AreEqual("canary", domain);
            Assert.AreEqual("canary", envOverride);
            Assert.AreEqual("/canary", routePrefix);
            Assert.IsNull(okReason);
        }

        [Test]
        public void ThrowingResolver_FailsClosedToDevelopment_NeverProduction()
        {
            TrafficClassRegistry.RegisterResolver(new ThrowingResolver());
            TrafficClassContext resolved = TrafficClassRegistry.ResolveCurrent();
            Assert.AreEqual(TrafficClass.Development, resolved.TrafficClass);
            Assert.IsTrue(resolved.IsDebugRunCompat);
            Assert.IsTrue(resolved.IsEditorCompat);
            Assert.IsFalse(resolved.FeedbackNotifySupportQueue);
        }

        private sealed class ThrowingResolver : ITrafficClassResolver
        {
            public TrafficClassContext Resolve() => throw new InvalidOperationException("boom");
        }

        private sealed class CapturingHttpClient : IEventBatchHttpClient
        {
            public readonly List<BatchHttpRequest> Requests = new();

            public Task<BatchHttpResult> SendAsync(BatchHttpRequest request, CancellationToken cancellationToken = default)
            {
                Requests.Add(request);
                string ok = "{\"schema_version\":2,\"ok\":true,\"total\":1,\"results\":[{\"index\":0,\"event_id\":\"POB:" +
                            new string('a', 32) + "\",\"status\":\"accepted\",\"http_status\":200}]}";
                return Task.FromResult(new BatchHttpResult(false, 200, ok, null, false));
            }
        }
    }
}
