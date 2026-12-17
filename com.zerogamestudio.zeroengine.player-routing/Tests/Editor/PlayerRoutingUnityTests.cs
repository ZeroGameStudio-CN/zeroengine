using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Networking;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.PlayerRouting.Tests
{
    [TestFixture]
    public sealed class PlayerRoutingUnityTests
    {
        [SetUp]
        public void SetUp()
        {
            PlayerRoutingHub.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            PlayerRoutingHub.ResetForTests();
        }

        private static PlayerRouteEndpoints CreateEndpoints()
        {
            return new PlayerRouteEndpoints(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                new[]
                {
                    "https://zerogamestudio.com",
                    "https://upload.zerogamestudio.com"
                });
        }

        private static PlayerRouteSelector CreateSelector(string isoCode, Func<TimeSpan> clock = null)
        {
            return new PlayerRouteSelector(new PlayerRouteSelectorOptions(CreateEndpoints())
            {
                RegionIsoCodeProvider = () => isoCode,
                MonotonicClock = clock ?? (() => TimeSpan.FromSeconds(100))
            });
        }

        [Test]
        public void Hub_ConfigAssetWinsOverLegacyAndDetectsLegacyOriginConflicts()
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
                Assert.IsTrue(PlayerRoutingHub.IsConfiguredFromAsset);
                Assert.AreEqual("production", PlayerRoutingHub.CurrentEnvironment);
                Assert.AreEqual(PlayerRouteLane.Direct, PlayerRoutingHub.GetSelector().PreferredLane);
                Assert.IsFalse(PlayerRoutingHub.HasLegacyOriginConflict);

                // Matching legacy origins produce no conflict and keep the same selector instance.
                PlayerRouteSelector before = PlayerRoutingHub.GetSelector();
                Assert.IsTrue(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://upload.zerogamestudio.com" },
                    sourceName: "ZGSAnalyticsConfig"));
                Assert.AreSame(before, PlayerRoutingHub.GetSelector());
                Assert.IsFalse(PlayerRoutingHub.HasLegacyOriginConflict);

                // Conflicting legacy origins are ignored (asset wins) and flagged.
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("conflict with active routing config"));
                Assert.IsTrue(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://old-direct.example.com",
                    "https://old-edge.example.com",
                    new[] { "https://upload.zerogamestudio.com" },
                    sourceName: "LegacyConfig"));
                Assert.AreSame(before, PlayerRoutingHub.GetSelector());
                Assert.IsTrue(PlayerRoutingHub.HasLegacyOriginConflict);
                StringAssert.Contains("LegacyConfig", PlayerRoutingHub.LegacyConflictMessage);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void Hub_LegacyMigrationMergesLogicalOriginsIntoSingleSelectorAndResetsForReload()
        {
            PlayerRoutingHub._resourceLoaderOverride = _ => null;
            Assert.IsTrue(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                new[] { "https://upload.zerogamestudio.com" },
                regionIsoCodeProvider: () => "CN",
                sourceName: "Analytics"));

            Assert.IsFalse(PlayerRoutingHub.IsConfiguredFromAsset);
            Assert.IsTrue(PlayerRoutingHub.GetSelector().Endpoints.IsAllowedLogicalUri(new Uri("https://upload.zerogamestudio.com/events")));
            Assert.IsFalse(PlayerRoutingHub.GetSelector().Endpoints.IsAllowedLogicalUri(new Uri("https://zerogamestudio.com/api/pob-leaderboards/v1/runs")));

            // Second module with same physical origins merges its logical origin into the single hub selector.
            Assert.IsTrue(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                new[] { "https://zerogamestudio.com" },
                regionIsoCodeProvider: () => "CN",
                sourceName: "Leaderboards"));

            PlayerRouteSelector merged = PlayerRoutingHub.GetSelector();
            Assert.IsTrue(merged.Endpoints.IsAllowedLogicalUri(new Uri("https://upload.zerogamestudio.com/events")));
            Assert.IsTrue(merged.Endpoints.IsAllowedLogicalUri(new Uri("https://zerogamestudio.com/api/pob-leaderboards/v1/runs")));

            // Domain Reload disabled reset clears state cleanly.
            long genBefore = merged.NetworkGeneration;
            PlayerRoutingHub.NotifyNetworkChanged();
            Assert.AreEqual(genBefore + 1, merged.NetworkGeneration);

            PlayerRoutingHub.ResetForReload();
            Assert.IsNull(PlayerRoutingHub.GetSelector());
            Assert.IsFalse(PlayerRoutingHub.IsConfiguredFromAsset);
            Assert.AreEqual(0, PlayerRoutingHub.NetworkChangeNotificationCount);

            // Automation isolation prevents any selector configuration.
            PlayerRoutingHub.DisableForAutomation();
            Assert.IsTrue(PlayerRoutingHub.IsAutomationIsolated);
            Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                new[] { "https://upload.zerogamestudio.com" }));
            Assert.IsNull(PlayerRoutingHub.GetSelector());
        }

        [Test]
        public void NetworkChangeDebounce_Enforces1sStabilityForegroundReachableAnd5sCooldown()
        {
            var state = default(NetworkChangeDebounceState);
            state.Initialize(NetworkReachability.ReachableViaLocalAreaNetwork, isForeground: true, nowRealtime: 10.0);

            // No change -> does not fire.
            Assert.IsFalse(state.TryConsumeNotification(12.0));

            // Disconnect (NotReachable) -> marks pending, does NOT fire while offline.
            state.OnReachabilitySample(NetworkReachability.NotReachable, 12.0);
            Assert.IsFalse(state.TryConsumeNotification(13.5));

            // Reconnect on cellular at t=14.0 -> must wait 1s stability (t=15.0).
            state.OnReachabilitySample(NetworkReachability.ReachableViaCarrierDataNetwork, 14.0);
            Assert.IsFalse(state.TryConsumeNotification(14.9));
            Assert.IsTrue(state.TryConsumeNotification(15.0));

            // Second rapid change at t=16.0 -> stable at t=17.0, but blocked by 5s cooldown until t=20.0.
            state.OnReachabilitySample(NetworkReachability.ReachableViaLocalAreaNetwork, 16.0);
            Assert.IsFalse(state.TryConsumeNotification(17.5));
            Assert.IsFalse(state.TryConsumeNotification(19.9));
            Assert.IsTrue(state.TryConsumeNotification(20.0));

            // Background pause blocks firing until foreground resume + 1s stability + 5s cooldown.
            state.OnPauseChanged(paused: true, 22.0);
            state.OnReachabilitySample(NetworkReachability.ReachableViaCarrierDataNetwork, 23.0);
            Assert.IsFalse(state.TryConsumeNotification(26.0));
            state.OnPauseChanged(paused: false, 26.0);
            Assert.IsFalse(state.TryConsumeNotification(26.9));
            Assert.IsTrue(state.TryConsumeNotification(27.0));
        }

        [Test]
        public void BoundedByteDownloadHandler_EnforcesLimitAndStrictUtf8()
        {
            MethodInfo receiveData = typeof(BoundedByteDownloadHandler)
                .GetMethod("ReceiveData", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(receiveData);

            using (var exact = new BoundedByteDownloadHandler(8))
            {
                byte[] p1 = Encoding.UTF8.GetBytes("1234");
                byte[] p2 = Encoding.UTF8.GetBytes("5678");
                Assert.IsTrue((bool)receiveData.Invoke(exact, new object[] { p1, p1.Length }));
                Assert.IsTrue((bool)receiveData.Invoke(exact, new object[] { p2, p2.Length }));
                Assert.IsFalse(exact.ExceededLimit);
                Assert.IsTrue(exact.TryDecodeUtf8Strict(out string decoded));
                Assert.AreEqual("12345678", decoded);
            }

            using (var over = new BoundedByteDownloadHandler(8))
            {
                byte[] p1 = Encoding.UTF8.GetBytes("12345678");
                byte[] p2 = Encoding.UTF8.GetBytes("9");
                Assert.IsTrue((bool)receiveData.Invoke(over, new object[] { p1, p1.Length }));
                Assert.IsFalse((bool)receiveData.Invoke(over, new object[] { p2, p2.Length }));
                Assert.IsTrue(over.ExceededLimit);
                Assert.IsFalse(over.TryDecodeUtf8Strict(out _));
            }

            using (var badUtf8 = new BoundedByteDownloadHandler(16))
            {
                byte[] invalid = { 0x7b, 0xff, 0xfe, 0x7d };
                Assert.IsTrue((bool)receiveData.Invoke(badUtf8, new object[] { invalid, invalid.Length }));
                Assert.IsFalse(badUtf8.TryDecodeUtf8Strict(out _));
            }
        }

        [Test]
        public async Task Executor_DirectBlackholeTimeout_ReservesSecondHopBudgetAndFailsOverToEdge()
        {
            TimeSpan clock = TimeSpan.FromSeconds(100);
            PlayerRouteSelector selector = CreateSelector("CN", () => clock);
            TimeSpan elapsed = TimeSpan.Zero;
            var seenAttempts = new List<(string Url, int TimeoutSec, PlayerRouteLane Lane)>();

            var spec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "leaderboard_catalog",
                Operation = "catalog",
                LogicalUrl = "https://zerogamestudio.com/api/pob-leaderboards/v1/catalog/production",
                ReplayPolicy = PlayerRouteReplayPolicy.ReadOnlyIdempotent,
                TotalBudget = TimeSpan.FromSeconds(6),
                SelectorOverride = selector
            };

            PlayerRouteHttpResponse response = await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                spec,
                CancellationToken.None,
                (s, ctx, ct) =>
                {
                    seenAttempts.Add((ctx.ResolvedUrl, ctx.AttemptTimeoutSeconds, ctx.Selection.Lane));
                    if (ctx.AttemptNumber == 1)
                    {
                        elapsed += TimeSpan.FromSeconds(ctx.AttemptTimeoutSeconds);
                        return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ConnectionError,
                            0,
                            error: "Request timeout",
                            timedOut: true,
                            resolvedUrl: ctx.ResolvedUrl));
                    }

                    return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.Success,
                        200,
                        bodyText: "{\"ok\":true}",
                        resolvedUrl: ctx.ResolvedUrl));
                },
                elapsedClock: () => elapsed);

            Assert.IsTrue(response.IsTransportSuccess);
            Assert.AreEqual(200, response.HttpStatusCode);
            Assert.AreEqual(2, response.AttemptsMade);
            Assert.AreEqual(2, seenAttempts.Count);
            Assert.AreEqual("https://game-direct.zerogamestudio.com/api/pob-leaderboards/v1/catalog/production", seenAttempts[0].Url);
            Assert.AreEqual(3, seenAttempts[0].TimeoutSec); // 6s budget -> attempt 1 reserves 3s for hop 2!
            Assert.AreEqual("https://game-edge.zerogamestudio.com/api/pob-leaderboards/v1/catalog/production", seenAttempts[1].Url);
            Assert.AreEqual(3, seenAttempts[1].TimeoutSec);

            // Service cooldown isolated to production:leaderboard_catalog; events still prefers Direct.
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                selector.Select("production:leaderboard_catalog", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                selector.Select("production:events", "events", PlayerRouteReplayPolicy.WriteWithSharedIdempotency).Lane);
        }

        [Test]
        public async Task Executor_EdgeChallengeFailsOver_VerifiedOrigin403NeverFailsOver()
        {
            PlayerRouteSelector selector = CreateSelector("US");
            var urls = new List<string>();

            // 1. Cloudflare 403 HTML challenge fails over from Edge -> Direct.
            var challengeSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "leaderboard_runs",
                Operation = "run_start",
                LogicalUrl = "https://zerogamestudio.com/api/pob-leaderboards/v1/runs",
                ReplayPolicy = PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                TotalBudget = TimeSpan.FromSeconds(15),
                SelectorOverride = selector
            };
            PlayerRouteHttpResponse challengeRes = await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                challengeSpec,
                CancellationToken.None,
                (s, ctx, ct) =>
                {
                    urls.Add(ctx.ResolvedUrl);
                    if (ctx.AttemptNumber == 1)
                    {
                        return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ProtocolError,
                            403,
                            bodyText: "<!DOCTYPE html><title>Just a moment...</title>",
                            headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["Content-Type"] = "text/html",
                                ["cf-mitigated"] = "challenge"
                            },
                            resolvedUrl: ctx.ResolvedUrl));
                    }

                    return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.Success,
                        201,
                        bodyText: "{\"runId\":\"r1\"}",
                        resolvedUrl: ctx.ResolvedUrl));
                });

            Assert.IsTrue(challengeRes.IsTransportSuccess);
            Assert.AreEqual(2, challengeRes.AttemptsMade);
            Assert.AreEqual("https://game-edge.zerogamestudio.com/api/pob-leaderboards/v1/runs", urls[0]);
            Assert.AreEqual("https://game-direct.zerogamestudio.com/api/pob-leaderboards/v1/runs", urls[1]);

            // 2. Verified origin 403 (X-ZGS-Leaderboard-Origin: v1) NEVER fails over!
            PlayerRouteSelector freshSelector = CreateSelector("US");
            int originAttempts = 0;
            var origin403Spec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "leaderboard_runs",
                Operation = "run_start",
                LogicalUrl = "https://zerogamestudio.com/api/pob-leaderboards/v1/runs",
                ReplayPolicy = PlayerRouteReplayPolicy.WriteWithSharedIdempotency,
                TotalBudget = TimeSpan.FromSeconds(15),
                SelectorOverride = freshSelector,
                OutcomeClassifier = snap => PlayerRouteHttpOutcomeClassifier.Classify(
                    transportFailed: true,
                    timedOut: false,
                    cancelled: false,
                    httpStatusCode: snap.HttpStatusCode,
                    contentType: snap.GetHeader("Content-Type"),
                    responseBody: snap.BodyText,
                    cfMitigatedHeader: snap.GetHeader("cf-mitigated"),
                    hasVerifiedOriginMarker: string.Equals(snap.GetHeader("X-ZGS-Leaderboard-Origin"), "v1", StringComparison.Ordinal),
                    hasKnownOriginCode: true)
            };

            PlayerRouteHttpResponse origin403Res = await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                origin403Spec,
                CancellationToken.None,
                (s, ctx, ct) =>
                {
                    originAttempts++;
                    return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ProtocolError,
                        403,
                        bodyText: "{\"error\":\"unsupported_build\"}",
                        headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["Content-Type"] = "application/json",
                            ["X-ZGS-Leaderboard-Origin"] = "v1"
                        },
                        resolvedUrl: ctx.ResolvedUrl));
                });

            Assert.AreEqual(1, originAttempts);
            Assert.AreEqual(403, origin403Res.HttpStatusCode);
            Assert.AreEqual(PlayerRouteOutcomeKind.BusinessRejection, origin403Res.Outcome.Kind);
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                freshSelector.Select("production:leaderboard_runs", "run_start", PlayerRouteReplayPolicy.WriteWithSharedIdempotency).Lane);
        }

        [Test]
        public async Task Executor_NonIdempotentTimeout_DeferFailover_And_ExactSignedUrl_EnforceStrictBoundaries()
        {
            // 1. NonIdempotentOrUnknown timeout (bytes may have reached server) MUST NOT replay!
            PlayerRouteSelector s1 = CreateSelector("CN");
            int nonIdempAttempts = 0;
            var nonIdempSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "upload_legacy",
                Operation = "upload_no_id",
                LogicalUrl = "https://upload.zerogamestudio.com/upload",
                ReplayPolicy = PlayerRouteReplayPolicy.NonIdempotentOrUnknown,
                TotalBudget = TimeSpan.FromSeconds(30),
                SelectorOverride = s1
            };
            PlayerRouteHttpResponse nonIdempRes = await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                nonIdempSpec,
                CancellationToken.None,
                (s, ctx, ct) =>
                {
                    nonIdempAttempts++;
                    return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ConnectionError,
                        0,
                        error: "Request timeout",
                        timedOut: true,
                        confirmedUnsent: false,
                        resolvedUrl: ctx.ResolvedUrl));
                });
            Assert.AreEqual(1, nonIdempAttempts);
            Assert.AreEqual(PlayerRouteOutcomeKind.Timeout, nonIdempRes.Outcome.Kind);
            // Next retry round picks Edge because Direct entered cooldown.
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                s1.Select("production:upload_legacy", "upload_no_id", PlayerRouteReplayPolicy.NonIdempotentOrUnknown).Lane);

            // 2. DeferFailoverToNextRetry never double-attempts within round, but enters cooldown for next round.
            PlayerRouteSelector s2 = CreateSelector("CN");
            int deferAttempts = 0;
            var deferSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "upload_control",
                Operation = "presign",
                LogicalUrl = "https://upload.zerogamestudio.com/upload/v2/presign",
                ReplayPolicy = PlayerRouteReplayPolicy.DeferFailoverToNextRetry,
                TotalBudget = TimeSpan.FromSeconds(15),
                SelectorOverride = s2
            };
            await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                deferSpec,
                CancellationToken.None,
                (s, ctx, ct) =>
                {
                    deferAttempts++;
                    return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ConnectionError,
                        0,
                        error: "Failed to connect",
                        confirmedUnsent: true,
                        resolvedUrl: ctx.ResolvedUrl));
                });
            Assert.AreEqual(1, deferAttempts);
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                s2.Select("production:upload_control", "presign", PlayerRouteReplayPolicy.DeferFailoverToNextRetry).Lane);

            // 3. ExactSignedUrl (COS presigned PUT) NEVER rewrites URL and NEVER contaminates selector!
            PlayerRouteSelector s3 = CreateSelector("CN");
            PlayerRoutingHub.Configure(s3);
            const string cosUrl = "https://zgs-analytics-uploads-1310396031.cos.ap-shanghai.myqcloud.com/staging/prod/feedback/POB/sub/att.bin?q-sign-algorithm=sha1&q-signature=deadbeef";
            string observedCosUrl = null;
            int cosAttempts = 0;
            var cosSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.ExactSignedUrl,
                Service = "upload_data",
                Operation = "cos_put",
                LogicalUrl = cosUrl,
                ReplayPolicy = PlayerRouteReplayPolicy.NonIdempotentOrUnknown,
                TotalBudget = TimeSpan.FromSeconds(90),
                SelectorOverride = s3
            };
            PlayerRouteHttpResponse cosRes = await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                cosSpec,
                CancellationToken.None,
                (s, ctx, ct) =>
                {
                    cosAttempts++;
                    observedCosUrl = ctx.ResolvedUrl;
                    return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                        UnityWebRequest.Result.ConnectionError,
                        0,
                        error: "Request timeout",
                        timedOut: true,
                        resolvedUrl: ctx.ResolvedUrl));
                });

            Assert.AreEqual(1, cosAttempts);
            Assert.AreEqual(cosUrl, observedCosUrl);
            Assert.IsFalse(cosRes.FinalSelection.IsValid);
            // Selector untouched -> all services still prefer Direct!
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                s3.Select("production:upload_data", "cos_put", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                s3.Select("production:upload_control", "presign", PlayerRouteReplayPolicy.DeferFailoverToNextRetry).Lane);
        }

        [Test]
        public async Task Executor_CancellationAndNeverFailoverCodes_DoNotPenalizeOrDoubleFire()
        {
            PlayerRouteSelector selector = CreateSelector("CN");

            // Cancellation throws and does NOT put Direct in cooldown.
            var cancelSpec = new PlayerRouteHttpRequestSpec
            {
                Mode = PlayerRouteMode.Routed,
                Service = "leaderboard_catalog",
                Operation = "catalog",
                LogicalUrl = "https://zerogamestudio.com/api/pob-leaderboards/v1/catalog/production",
                ReplayPolicy = PlayerRouteReplayPolicy.ReadOnlyIdempotent,
                TotalBudget = TimeSpan.FromSeconds(6),
                SelectorOverride = selector
            };
            Assert.ThrowsAsync<TaskCanceledException>(async () =>
                await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                    cancelSpec,
                    CancellationToken.None,
                    (s, ctx, ct) => Task.FromCanceled<PlayerRouteHttpAttemptSnapshot>(new CancellationToken(true))));
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                selector.Select("production:leaderboard_catalog", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);

            // 429, 413, 502 NEVER fail over and do NOT put Direct in cooldown.
            foreach (int code in new[] { 429, 413, 502 })
            {
                int count = 0;
                PlayerRouteHttpResponse res = await UnityPlayerRouteHttpExecutor.ExecuteAsync(
                    cancelSpec,
                    CancellationToken.None,
                    (s, ctx, ct) =>
                    {
                        count++;
                        return Task.FromResult(new PlayerRouteHttpAttemptSnapshot(
                            UnityWebRequest.Result.ProtocolError,
                            code,
                            bodyText: "{\"error\":\"limit\"}",
                            resolvedUrl: ctx.ResolvedUrl));
                    });
                Assert.AreEqual(1, count, $"HTTP {code} must never trigger failover.");
                Assert.AreEqual(code, res.HttpStatusCode);
            }

            Assert.AreEqual(
                PlayerRouteLane.Direct,
                selector.Select("production:leaderboard_catalog", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);
        }

        [Test]
        public void Hub_DisabledOrInvalidConfigAssetBlocksLegacyResurrectionAndAllowsReEnable()
        {
            var config = ScriptableObject.CreateInstance<ZeroEnginePlayerRoutingConfig>();
            try
            {
                // 1. Explicit kill switch (enabled = false) applied BEFORE legacy configs.
                config.enabled = false;
                config.environment = "production";
                config.directOrigin = "https://game-direct.zerogamestudio.com";
                config.edgeOrigin = "https://game-edge.zerogamestudio.com";
                config.allowedLogicalOrigins = new[] { "https://zerogamestudio.com", "https://upload.zerogamestudio.com" };

                Assert.IsFalse(PlayerRoutingHub.TryApplyConfigAsset(config, out string disabledError));
                Assert.AreEqual("disabled", disabledError);
                Assert.IsTrue(PlayerRoutingHub.IsDisabledByAsset);
                Assert.IsFalse(PlayerRoutingHub.IsConfiguredFromAsset);
                Assert.IsNull(PlayerRoutingHub.GetSelector());

                Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://upload.zerogamestudio.com" },
                    sourceName: "ZGSAnalyticsConfig"));
                Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://zerogamestudio.com" },
                    sourceName: "LeaderboardTrust"));
                Assert.IsNull(PlayerRoutingHub.GetSelector());

                // 2. Legacy-first init order with disabled Resources asset loaded lazily on FIRST legacy call (EditMode & PlayMode),
                //    AND a failed custom-path probe ("MissingCustom") MUST NOT suppress the default path lookup!
                PlayerRoutingHub.ResetForTests();
                int defaultResourceLookups = 0;
                PlayerRoutingHub._resourceLoaderOverride = path =>
                {
                    if (string.Equals(path, ZeroEnginePlayerRoutingConfig.DefaultResourcePath, StringComparison.Ordinal))
                    {
                        defaultResourceLookups++;
                        return config;
                    }
                    return null;
                };
                Assert.IsFalse(PlayerRoutingHub.TryLoadFromResources("MissingCustom"));
                Assert.AreEqual(0, defaultResourceLookups);
                Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://upload.zerogamestudio.com" },
                    sourceName: "ZGSAnalyticsConfig"));
                Assert.AreEqual(1, defaultResourceLookups, "First legacy call after custom probe must still consult default Resources config.");
                Assert.IsTrue(PlayerRoutingHub.IsDisabledByAsset);
                Assert.IsNull(PlayerRoutingHub.GetSelector());
                Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://zerogamestudio.com" },
                    sourceName: "LeaderboardTrust"));
                Assert.AreEqual(1, defaultResourceLookups, "Subsequent legacy calls should reuse cached _resourcesAttempted state.");
                Assert.IsNull(PlayerRoutingHub.GetSelector());

                // 3. No Resources asset present -> legacy migration succeeds, then explicit kill switch overrides and blocks further legacy calls.
                PlayerRoutingHub.ResetForTests();
                PlayerRoutingHub._resourceLoaderOverride = _ => null;
                Assert.IsTrue(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://upload.zerogamestudio.com" },
                    regionIsoCodeProvider: () => "CN",
                    sourceName: "ZGSAnalyticsConfig"));
                Assert.IsNotNull(PlayerRoutingHub.GetSelector());

                Assert.IsFalse(PlayerRoutingHub.TryApplyConfigAsset(config, out disabledError));
                Assert.AreEqual("disabled", disabledError);
                Assert.IsTrue(PlayerRoutingHub.IsDisabledByAsset);
                Assert.IsNull(PlayerRoutingHub.GetSelector());
                Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://zerogamestudio.com" },
                    sourceName: "LeaderboardTrust"));
                Assert.IsNull(PlayerRoutingHub.GetSelector());

                // 4. Real on-disk disabled Resources asset in EditMode blocks legacy resurrection without overrides.
                string tempRoot = "Assets/__PlayerRoutingKillSwitchTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                string tempResources = tempRoot + "/Resources";
                string realDisabledPath = tempResources + "/" + ZeroEnginePlayerRoutingConfig.DefaultResourcePath + ".asset";
                try
                {
                    if (Resources.Load<ZeroEnginePlayerRoutingConfig>(ZeroEnginePlayerRoutingConfig.DefaultResourcePath) == null)
                    {
                        System.IO.Directory.CreateDirectory(System.IO.Path.GetFullPath(tempResources));
                        var diskAsset = ScriptableObject.CreateInstance<ZeroEnginePlayerRoutingConfig>();
                        diskAsset.enabled = false;
                        diskAsset.directOrigin = "https://game-direct.zerogamestudio.com";
                        diskAsset.edgeOrigin = "https://game-edge.zerogamestudio.com";
                        UnityEditor.AssetDatabase.CreateAsset(diskAsset, realDisabledPath);
                        UnityEditor.AssetDatabase.SaveAssets();
                        UnityEditor.AssetDatabase.Refresh(UnityEditor.ImportAssetOptions.ForceSynchronousImport);

                        PlayerRoutingHub.ResetForTests();
                        Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                            "https://game-direct.zerogamestudio.com",
                            "https://game-edge.zerogamestudio.com",
                            new[] { "https://upload.zerogamestudio.com" },
                            sourceName: "ZGSAnalyticsConfig"));
                        Assert.IsTrue(PlayerRoutingHub.IsDisabledByAsset);
                        Assert.IsNull(PlayerRoutingHub.GetSelector());
                    }
                }
                finally
                {
                    if (UnityEditor.AssetDatabase.IsValidFolder(tempRoot))
                    {
                        UnityEditor.AssetDatabase.DeleteAsset(tempRoot);
                        UnityEditor.AssetDatabase.Refresh(UnityEditor.ImportAssetOptions.ForceSynchronousImport);
                    }
                }

                // 5. Invalid enabled asset fails closed without falling back to legacy origins.
                PlayerRoutingHub.ResetForTests();
                config.enabled = true;
                config.directOrigin = "http://insecure.invalid";
                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Invalid ZeroEnginePlayerRoutingConfig"));
                Assert.IsFalse(PlayerRoutingHub.TryApplyConfigAsset(config, out string invalidError));
                Assert.AreNotEqual("disabled", invalidError);
                Assert.IsFalse(PlayerRoutingHub.IsDisabledByAsset);
                Assert.IsNull(PlayerRoutingHub.GetSelector());
                Assert.IsFalse(PlayerRoutingHub.TryConfigureFromLegacyIfUnconfigured(
                    "https://game-direct.zerogamestudio.com",
                    "https://game-edge.zerogamestudio.com",
                    new[] { "https://upload.zerogamestudio.com" },
                    sourceName: "ZGSAnalyticsConfig"));
                Assert.IsNull(PlayerRoutingHub.GetSelector());

                // 6. Re-enabling valid asset restores active selector cleanly.
                config.enabled = true;
                config.directOrigin = "https://game-direct.zerogamestudio.com";
                config.edgeOrigin = "https://game-edge.zerogamestudio.com";
                Assert.IsTrue(PlayerRoutingHub.TryApplyConfigAsset(config, out string okError), okError);
                Assert.IsFalse(PlayerRoutingHub.IsDisabledByAsset);
                Assert.IsTrue(PlayerRoutingHub.IsConfiguredFromAsset);
                Assert.IsNotNull(PlayerRoutingHub.GetSelector());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(config);
            }
        }
    }
}
