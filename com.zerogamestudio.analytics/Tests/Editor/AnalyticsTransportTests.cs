using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics.Tests.Editor
{
    [TestFixture]
    public class AnalyticsTransportTests
    {
        private const string QueueKey = "zgs_analytics_transport_tests";

        [SetUp]
        public void SetUp()
        {
            PlayerPrefs.DeleteKey(QueueKey);
            PlayerPrefs.Save();
            SessionInfo.Initialize();
            SessionInfo.ResetEventSequenceForTests();
            AnalyticsService.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            AnalyticsConfig.RouteSelector = null;
            PlayerRoutingHub.ResetForTests();
            AnalyticsService.ResetForTests();
            PlayerPrefs.DeleteKey(QueueKey);
            PlayerPrefs.Save();
        }

        [Test]
        public void TryLogEvent_DurableEnvelope_FreezesTopLevelIdentityTimeAndSequence()
        {
            var queue = new OfflineQueue(10, QueueKey);
            var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", queue);
            const string eventId = "pob2.0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            const long occurredAt = 1784102400123L;
            var parameters = new Dictionary<string, object>
            {
                ["event_id"] = "must-not-leak",
                ["session_event_sequence"] = 999,
                ["damage"] = 12.5f,
                ["won"] = true
            };

            bool accepted = provider.TryLogEvent(
                "game_end",
                parameters,
                new AnalyticsEventOptions(eventId, occurredAt, durable: true));

            Assert.IsTrue(accepted);
            string json = queue.GetPendingJsonSnapshot()[0];
            StringAssert.StartsWith($"{{\"event_id\":\"{eventId}\",", json);
            StringAssert.Contains($"\"ts\":{occurredAt}", json);
            StringAssert.Contains("\"damage\":12.5", json);
            StringAssert.Contains("\"won\":true", json);
            StringAssert.Contains("\"session_event_sequence\":1", json);

            string props = json.Substring(json.IndexOf("\"props\"", StringComparison.Ordinal));
            Assert.IsFalse(props.Contains("\"event_id\""));
            Assert.AreEqual("must-not-leak", parameters["event_id"]);
            Assert.AreEqual(999, parameters["session_event_sequence"]);

            var reloaded = new OfflineQueue(10, QueueKey);
            Assert.AreEqual(json, reloaded.GetPendingJsonSnapshot()[0]);
            Assert.IsTrue(reloaded.GetDurabilitySnapshot()[0]);
        }

        [Test]
        public void DualEntryRouting_RewritesAllowlistedAnalyticsUrlsAndNeverTouchesCosPresignedUrls()
        {
            Assert.IsTrue(AnalyticsConfig.ConfigureDualEntryRouting(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                "https://upload.zerogamestudio.com",
                regionIsoCodeProvider: () => "CN"));

            string directEvents = AnalyticsRouteAdapter.SelectAndResolveUrl(
                "https://upload.zerogamestudio.com/events",
                "events",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out PlayerRouteSelection sel);
            Assert.AreEqual("https://game-direct.zerogamestudio.com/events", directEvents);
            Assert.IsTrue(sel.IsValid);
            Assert.AreEqual(PlayerRouteLane.Direct, sel.Lane);

            // Failover switches single retry to Edge lane.
            Assert.IsTrue(AnalyticsRouteAdapter.TryFailover(
                sel,
                PlayerRouteOutcome.TransportError(confirmedUnsent: true),
                TimeSpan.FromSeconds(5),
                out PlayerRouteSelection backup));
            Assert.AreEqual(PlayerRouteLane.Edge, backup.Lane);
            Assert.AreEqual(
                "https://game-edge.zerogamestudio.com/events",
                AnalyticsRouteAdapter.RewriteForSelection("https://upload.zerogamestudio.com/events", backup));

            // COS presigned PUT URL must NEVER be rewritten.
            const string cosUrl = "https://zgs-analytics-uploads-1310396031.cos.ap-shanghai.myqcloud.com/staging/prod/abc.zip?q-sign-algorithm=sha1";
            string resolvedCos = AnalyticsRouteAdapter.SelectAndResolveUrl(
                cosUrl,
                "cos_put",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out PlayerRouteSelection cosSel);
            Assert.AreEqual(cosUrl, resolvedCos);
            Assert.IsFalse(cosSel.IsValid);

            // Overseas region defaults to Edge.
            Assert.IsTrue(AnalyticsConfig.ConfigureDualEntryRouting(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                "https://upload.zerogamestudio.com",
                regionIsoCodeProvider: () => "US"));
            string edgePresign = AnalyticsRouteAdapter.SelectAndResolveUrl(
                "https://upload.zerogamestudio.com/upload/v2/presign",
                "upload_presign",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out _);
            Assert.AreEqual("https://game-edge.zerogamestudio.com/upload/v2/presign", edgePresign);
        }

        [Test]
        public void AnalyticsConfig_InheritsSingleProcessWidePlayerRoutingHubAndRespectsAssetPriority()
        {
            var config = ScriptableObject.CreateInstance<ZeroEnginePlayerRoutingConfig>();
            try
            {
                config.enabled = true;
                config.environment = "production";
                config.directOrigin = "https://game-direct.zerogamestudio.com";
                config.edgeOrigin = "https://game-edge.zerogamestudio.com";
                config.allowedLogicalOrigins = new[] { "https://zerogamestudio.com", "https://upload.zerogamestudio.com" };
                config.regionMode = PlayerRouteRegionMode.ForceDirect;

                Assert.IsTrue(PlayerRoutingHub.TryApplyConfigAsset(config, out string error), error);
                AnalyticsConfig.RouteSelector = null;

                // Analytics inherits the exact process-wide hub selector without per-game origin config.
                Assert.AreSame(PlayerRoutingHub.GetSelector(), AnalyticsConfig.RouteSelector);
                string directEvents = AnalyticsRouteAdapter.SelectAndResolveUrl(
                    "https://upload.zerogamestudio.com/events",
                    "events",
                    PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                    out PlayerRouteSelection sel);
                Assert.AreEqual("https://game-direct.zerogamestudio.com/events", directEvents);
                Assert.AreEqual("production:analytics", sel.Service);

                // Calling legacy ConfigureDualEntryRouting with empty origins keeps Hub active.
                Assert.IsFalse(AnalyticsConfig.ConfigureDualEntryRouting("", "", "https://upload.zerogamestudio.com"));
                Assert.AreSame(PlayerRoutingHub.GetSelector(), AnalyticsConfig.RouteSelector);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void ConfiguredProperties_AreIncludedInSdkSessionAndPreserveFrozenEventFields()
        {
            AnalyticsBootstrap.ConfigureEventProperties(name => name is "session_start" or "game_end"
                ? new Dictionary<string, object>
                {
                    ["steam_branch"] = "pobtest",
                    ["steam_build_id"] = 27012397,
                    ["event_id"] = "must-not-leak",
                }
                : null);

            try
            {
                var queue = new OfflineQueue(10, QueueKey);
                var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", queue);
                provider.Initialize(SessionInfo.UserId);
                Assert.IsTrue(provider.TryLogEvent("game_end", new Dictionary<string, object>
                {
                    ["steam_branch"] = "public",
                    ["steam_build_id"] = 26899465,
                }, default));
                Assert.IsTrue(provider.TryLogEvent("other_event", null, default));

                string[] events = queue.GetPendingJsonSnapshot();
                Assert.That(events, Has.Length.EqualTo(3));
                StringAssert.Contains("\"event\":\"session_start\"", events[0]);
                StringAssert.Contains("\"steam_branch\":\"pobtest\"", events[0]);
                StringAssert.Contains("\"steam_build_id\":27012397", events[0]);
                StringAssert.DoesNotContain("must-not-leak", events[0]);
                StringAssert.Contains("\"steam_branch\":\"public\"", events[1]);
                StringAssert.Contains("\"steam_build_id\":26899465", events[1]);
                StringAssert.DoesNotContain("\"steam_branch\"", events[2]);
            }
            finally
            {
                AnalyticsBootstrap.ConfigureEventProperties(null);
            }
        }

        [Test]
        public void TryLogEvent_TwoEvents_UsesStrictlyIncreasingReservedSequence()
        {
            var queue = new OfflineQueue(10, QueueKey);
            var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", queue);

            Assert.IsTrue(provider.TryLogEvent("first", null, default));
            Assert.IsTrue(provider.TryLogEvent("second", null, default));

            string[] events = queue.GetPendingJsonSnapshot();
            long first = ExtractSequence(events[0]);
            long second = ExtractSequence(events[1]);
            Assert.AreEqual(first + 1, second);
        }

        [Test]
        public void TryLogEvent_InvalidExplicitEventId_ReturnsFalseWithoutEnqueue()
        {
            var queue = new OfflineQueue(10, QueueKey);
            var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", queue);

            bool accepted = provider.TryLogEvent(
                "game_end",
                null,
                new AnalyticsEventOptions("invalid id with spaces", durable: true));

            Assert.IsFalse(accepted);
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public void Enqueue_DurableAfterBuffered_PersistsBothInOriginalOrder()
        {
            var queue = new OfflineQueue(3, QueueKey);
            Assert.IsTrue(queue.Enqueue("{\"event\":\"buffered\"}"));
            Assert.AreEqual(0, new OfflineQueue(3, QueueKey).Count);

            Assert.IsTrue(queue.Enqueue("{\"event\":\"durable\"}", durable: true));

            var reloaded = new OfflineQueue(3, QueueKey);
            CollectionAssert.AreEqual(
                new[] { "{\"event\":\"buffered\"}", "{\"event\":\"durable\"}" },
                reloaded.GetPendingJsonSnapshot());
            CollectionAssert.AreEqual(new[] { false, true }, reloaded.GetDurabilitySnapshot());
        }

        [Test]
        public void Enqueue_FullQueue_EvictsBufferedBeforeDurable()
        {
            var queue = new OfflineQueue(2, QueueKey);
            Assert.IsTrue(queue.Enqueue("{\"event\":\"buffered\"}"));
            Assert.IsTrue(queue.Enqueue("{\"event\":\"durable-1\"}", durable: true));

            Assert.IsTrue(queue.Enqueue("{\"event\":\"durable-2\"}", durable: true));

            CollectionAssert.AreEqual(
                new[] { "{\"event\":\"durable-1\"}", "{\"event\":\"durable-2\"}" },
                queue.GetPendingJsonSnapshot());
            CollectionAssert.AreEqual(new[] { true, true }, queue.GetDurabilitySnapshot());
        }

        [Test]
        public void Enqueue_FullDurableQueue_RejectsNewDurableWithoutDroppingExisting()
        {
            var queue = new OfflineQueue(2, QueueKey);
            Assert.IsTrue(queue.Enqueue("{\"event\":\"durable-1\"}", durable: true));
            Assert.IsTrue(queue.Enqueue("{\"event\":\"durable-2\"}", durable: true));

            Assert.IsFalse(queue.Enqueue("{\"event\":\"durable-3\"}", durable: true));

            CollectionAssert.AreEqual(
                new[] { "{\"event\":\"durable-1\"}", "{\"event\":\"durable-2\"}" },
                queue.GetPendingJsonSnapshot());
        }

        [Test]
        public void Enqueue_SerializationFailure_ReturnsFalse()
        {
            var queue = new OfflineQueue(2, QueueKey);

            Assert.IsFalse(queue.Enqueue(new ThrowingEvent(), durable: true));
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public void AnalyticsService_WithoutUploadProvider_ReturnsFalse()
        {
            Assert.IsFalse(AnalyticsService.TryLogEvent("game_end", null, default));
        }

        [Test]
        public void AnalyticsService_LegacyProvider_RemainsCompatibleButCannotClaimEnqueue()
        {
            var provider = new LegacyProvider();
            AnalyticsService.AddProvider(provider);

            bool accepted = AnalyticsService.TryLogEvent("legacy_event", null, default);

            Assert.IsFalse(accepted);
            Assert.AreEqual(1, provider.LogEventCalls);
        }

        [Test]
        public void AnalyticsService_Flush_InvokesOnlyFlushCapableProviders()
        {
            var legacyProvider = new LegacyProvider();
            var flushProvider = new FlushProvider();
            AnalyticsService.AddProvider(legacyProvider);
            AnalyticsService.AddProvider(flushProvider);

            AnalyticsService.Flush();

            Assert.AreEqual(0, legacyProvider.FlushCalls);
            Assert.AreEqual(1, flushProvider.FlushCalls);
        }

        private static long ExtractSequence(string json)
        {
            Match match = Regex.Match(json, "\\\"session_event_sequence\\\":(?<value>[0-9]+)");
            Assert.IsTrue(match.Success, json);
            return long.Parse(match.Groups["value"].Value);
        }

        private sealed class ThrowingEvent : ISerializableEvent
        {
            public string ToJson()
            {
                throw new InvalidOperationException("serialization failed");
            }
        }

        private sealed class LegacyProvider : IAnalyticsProvider
        {
            public int LogEventCalls { get; private set; }
            public int FlushCalls { get; private set; }

            public void Initialize(string userId) { }

            public void LogEvent(string eventName, Dictionary<string, object> parameters = null)
            {
                LogEventCalls++;
            }

            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string screenName) { }
            public void LogError(string error, string stackTrace) { }
            public void Flush() { FlushCalls++; }
        }

        private sealed class FlushProvider : IAnalyticsFlushProvider
        {
            public int FlushCalls { get; private set; }

            public void Initialize(string userId) { }
            public void LogEvent(string eventName, Dictionary<string, object> parameters = null) { }
            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string screenName) { }
            public void LogError(string error, string stackTrace) { }
            public void Flush() { FlushCalls++; }
        }
    }
}
