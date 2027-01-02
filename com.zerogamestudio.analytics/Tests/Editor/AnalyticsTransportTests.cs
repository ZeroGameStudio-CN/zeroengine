using System;
using System.Collections.Generic;
using System.IO;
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
        private string _tempDir;
        private readonly List<IDisposable> _disposables = new();

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "zgs_analytics_transport_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            SessionInfo.Initialize();
            SessionInfo.ResetEventSequenceForTests();
            AnalyticsService.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            AnalyticsConfig.RouteSelector = null;
            AnalyticsConfig.StoreChannel = null;
            PlayerRoutingHub.ResetForTests();
            AnalyticsService.ResetForTests();
            for (int i = _disposables.Count - 1; i >= 0; i--)
            {
                try { _disposables[i].Dispose(); } catch { }
            }
            _disposables.Clear();
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        private FileEventQueueStore CreateStore(string name, int maxEvents = 10)
        {
            var store = new FileEventQueueStore(Path.Combine(_tempDir, name), maxEvents: maxEvents, minFreeDiskBytes: 0);
            _disposables.Add(store);
            return store;
        }

        [Test]
        public void TryLogEvent_DurableV2Envelope_FreezesCanonicalIdentityTimeSequenceAndTopLevelFields()
        {
            var store = CreateStore("durable");
            var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", store, storeChannel: "steam");
            string eventId = "POB:" + new string('a', 32);
            const long occurredAt = 1784102400123L;
            var parameters = new Dictionary<string, object>
            {
                ["event_id"] = "must-not-leak",
                ["damage"] = 12.5f,
                ["bad_float"] = float.NaN,
                ["bad_inf"] = double.PositiveInfinity,
                ["won"] = true
            };

            bool accepted = provider.TryLogEvent(
                "game_end",
                parameters,
                new AnalyticsEventOptions(eventId, occurredAt, durable: true));

            Assert.IsTrue(accepted);
            string json = store.GetPendingJsonSnapshot()[0];
            StringAssert.StartsWith($"{{\"event_id\":\"{eventId}\",\"schema_version\":2,\"app_id\":\"POB\",", json);
            StringAssert.Contains($"\"ts\":{occurredAt}", json);
            StringAssert.Contains("\"seq\":1", json);
            StringAssert.Contains("\"store_channel\":\"steam\"", json);
            StringAssert.Contains("\"damage\":12.5", json);
            StringAssert.Contains("\"bad_float\":null", json);
            StringAssert.Contains("\"bad_inf\":null", json);
            StringAssert.Contains("\"won\":true", json);

            string props = json.Substring(json.IndexOf("\"props\"", StringComparison.Ordinal));
            Assert.IsFalse(props.Contains("\"event_id\""));
            Assert.AreEqual("must-not-leak", parameters["event_id"]);

            store.Dispose();
            var reloaded = CreateStore("durable");
            Assert.AreEqual(json, reloaded.GetPendingJsonSnapshot()[0]);
            Assert.IsTrue(reloaded.GetDurabilitySnapshot()[0]);
        }

        [Test]
        public void DualEntryRouting_RewritesAllowlistedAnalyticsV2UrlsAndNeverTouchesCosPresignedUrls()
        {
            Assert.IsTrue(AnalyticsConfig.ConfigureDualEntryRouting(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                "https://upload.zerogamestudio.com",
                regionIsoCodeProvider: () => "CN"));

            string directEvents = AnalyticsRouteAdapter.SelectAndResolveUrl(
                "https://upload.zerogamestudio.com/events/v2/batch",
                "events_v2_batch",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out PlayerRouteSelection sel);
            Assert.AreEqual("https://game-direct.zerogamestudio.com/events/v2/batch", directEvents);
            Assert.IsTrue(sel.IsValid);
            Assert.AreEqual(PlayerRouteLane.Direct, sel.Lane);

            Assert.IsTrue(AnalyticsRouteAdapter.TryFailover(
                sel,
                PlayerRouteOutcome.TransportError(confirmedUnsent: true),
                TimeSpan.FromSeconds(5),
                out PlayerRouteSelection backup));
            Assert.AreEqual(PlayerRouteLane.Edge, backup.Lane);
            Assert.AreEqual(
                "https://game-edge.zerogamestudio.com/events/v2/batch",
                AnalyticsRouteAdapter.RewriteForSelection("https://upload.zerogamestudio.com/events/v2/batch", backup));

            const string cosUrl = "https://zgs-analytics-uploads-1310396031.cos.ap-shanghai.myqcloud.com/staging/prod/abc.zip?q-sign-algorithm=sha1";
            string resolvedCos = AnalyticsRouteAdapter.SelectAndResolveUrl(
                cosUrl,
                "cos_put",
                PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                out PlayerRouteSelection cosSel);
            Assert.AreEqual(cosUrl, resolvedCos);
            Assert.IsFalse(cosSel.IsValid);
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

                Assert.AreSame(PlayerRoutingHub.GetSelector(), AnalyticsConfig.RouteSelector);
                string directEvents = AnalyticsRouteAdapter.SelectAndResolveUrl(
                    "https://upload.zerogamestudio.com/events/v2/batch",
                    "events_v2_batch",
                    PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                    out PlayerRouteSelection sel);
                Assert.AreEqual("https://game-direct.zerogamestudio.com/events/v2/batch", directEvents);
                Assert.AreEqual("production:analytics", sel.Service);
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
                var store = CreateStore("props");
                var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", store);
                provider.Initialize(SessionInfo.UserId);
                Assert.IsTrue(provider.TryLogEvent("game_end", new Dictionary<string, object>
                {
                    ["steam_branch"] = "public",
                    ["steam_build_id"] = 26899465,
                }, default));
                Assert.IsTrue(provider.TryLogEvent("other_event", null, default));

                string[] events = store.GetPendingJsonSnapshot();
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
        public void TryLogEvent_TwoEvents_UsesStrictlyIncreasingSequenceAndCanonicalV2Ids()
        {
            var store = CreateStore("seq");
            var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", store);

            Assert.IsTrue(provider.TryLogEvent("first", null, default));
            Assert.IsTrue(provider.TryLogEvent("second", null, default));

            string[] events = store.GetPendingJsonSnapshot();
            long first = ExtractSequence(events[0]);
            long second = ExtractSequence(events[1]);
            Assert.AreEqual(first + 1, second);
            Assert.IsTrue(Regex.IsMatch(events[0], "^\\{\"event_id\":\"POB:[0-9a-f]{32}\","));
        }

        [Test]
        public void TryLogEvent_InvalidExplicitEventId_ReturnsFalseWithoutEnqueue()
        {
            var store = CreateStore("invalid");
            var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", store);

            bool accepted = provider.TryLogEvent(
                "game_end",
                null,
                new AnalyticsEventOptions("invalid id with spaces", durable: true));

            Assert.IsFalse(accepted);
            Assert.AreEqual(0, store.Count);
        }

        [Test]
        public void Enqueue_DurableAfterBuffered_PersistsBothInOriginalOrder()
        {
            var store = CreateStore("order", maxEvents: 3);
            Assert.IsTrue(store.Enqueue("POB:" + new string('1', 32), "{\"event\":\"buffered\"}", false));
            Assert.IsTrue(store.Enqueue("POB:" + new string('2', 32), "{\"event\":\"durable\"}", true));
            store.Dispose();

            var reloaded = CreateStore("order", maxEvents: 3);
            CollectionAssert.AreEqual(
                new[] { "{\"event\":\"buffered\"}", "{\"event\":\"durable\"}" },
                reloaded.GetPendingJsonSnapshot());
            CollectionAssert.AreEqual(new[] { false, true }, reloaded.GetDurabilitySnapshot());
        }

        [Test]
        public void Enqueue_FullQueue_EvictsBufferedBeforeDurableAndNeverDropsExistingDurable()
        {
            var store = CreateStore("evict", maxEvents: 2);
            Assert.IsTrue(store.Enqueue("POB:" + new string('1', 32), "{\"event\":\"buffered\"}", false));
            Assert.IsTrue(store.Enqueue("POB:" + new string('2', 32), "{\"event\":\"durable-1\"}", true));
            Assert.IsTrue(store.Enqueue("POB:" + new string('3', 32), "{\"event\":\"durable-2\"}", true));

            CollectionAssert.AreEqual(
                new[] { "{\"event\":\"durable-1\"}", "{\"event\":\"durable-2\"}" },
                store.GetPendingJsonSnapshot());
            CollectionAssert.AreEqual(new[] { true, true }, store.GetDurabilitySnapshot());
            Assert.AreEqual(1, store.Stats.DroppedBuffered);

            Assert.IsFalse(store.Enqueue("POB:" + new string('4', 32), "{\"event\":\"durable-3\"}", true));
            Assert.AreEqual(1, store.Stats.DroppedDurable);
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

        [Test]
        public void SessionManager_MobilePausePersistsPendingSessionEnd_BackfillsOnceOnNextColdStartAndClearsOnResume()
        {
            string stateDir = Path.Combine(_tempDir, "session-state");
            SessionManager.PendingSessionEndDirectoryOverrideForTests = stateDir;
            try
            {
                var store = CreateStore("mobile-session-end", maxEvents: 10);
                var provider = new ZGSServerProvider("https://example.invalid", "secret", "POB", store, storeChannel: "appstore");
                SessionManager.Instance.StartSession(provider);

                long pausedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000L;
                string previousSessionId = SessionInfo.SessionId;

                // Pause on mobile -> writes pending snapshot; resume -> clears it.
                SessionManager.Instance.HandleApplicationPause(true, isMobilePlatform: true, flushProvider: false, nowUtcMsOverride: pausedAtMs);
                string pendingFile = Path.Combine(stateDir, "pending-session-end.v1.json");
                Assert.IsTrue(File.Exists(pendingFile));

                SessionManager.Instance.HandleApplicationPause(false, isMobilePlatform: true, flushProvider: false);
                Assert.IsFalse(File.Exists(pendingFile));

                // Pause again and simulate OS background kill (no quit callback), then cold start new session.
                SessionManager.Instance.HandleApplicationPause(true, isMobilePlatform: true, flushProvider: false, nowUtcMsOverride: pausedAtMs);
                Assert.IsTrue(File.Exists(pendingFile));
                SessionManager.Instance.StopSession();

                // Reset SessionInfo to simulate a new process/session ID on next launch.
                typeof(SessionInfo).GetField("_initialized", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.SetValue(null, false);
                typeof(SessionInfo).GetField("_sessionId", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.SetValue(null, null);

                provider.Initialize(SessionInfo.UserId);
                Assert.AreNotEqual(previousSessionId, SessionInfo.SessionId);
                Assert.IsFalse(File.Exists(pendingFile), "Pending session_end file must be deleted after durable backfill.");

                string[] events = store.GetPendingJsonSnapshot();
                Assert.That(events, Has.Length.EqualTo(2));
                StringAssert.Contains("\"event\":\"session_end\"", events[0]);
                StringAssert.Contains($"\"session_id\":\"{previousSessionId}\"", events[0]);
                StringAssert.Contains("\"seq\":0", events[0]);
                StringAssert.Contains("\"ended_in_background\":true", events[0]);
                StringAssert.Contains($"\"previous_session_id\":\"{previousSessionId}\"", events[0]);
                StringAssert.Contains($"\"ts\":{pausedAtMs}", events[0]);
                StringAssert.Contains("\"event\":\"session_start\"", events[1]);
                StringAssert.Contains($"\"session_id\":\"{SessionInfo.SessionId}\"", events[1]);
                StringAssert.Contains("\"seq\":1", events[1]);
            }
            finally
            {
                SessionManager.Instance.StopSession();
                SessionManager.PendingSessionEndDirectoryOverrideForTests = null;
            }
        }

        private static long ExtractSequence(string json)
        {
            Match match = Regex.Match(json, "\"seq\":(\\d+)");
            Assert.IsTrue(match.Success, json);
            return long.Parse(match.Groups[1].Value);
        }

        private class LegacyProvider : IAnalyticsProvider
        {
            public int LogEventCalls { get; private set; }
            public int FlushCalls { get; private set; }

            public void Initialize(string userId) { }
            public void LogEvent(string eventName, Dictionary<string, object> parameters = null) => LogEventCalls++;
            public void SetUserProperty(string key, object value) { }
            public void TrackScreen(string screenName) { }
            public void LogError(string error, string stackTrace) { }
            public void Flush() => FlushCalls++;
        }

        private sealed class FlushProvider : LegacyProvider, IAnalyticsFlushProvider { }
    }
}
