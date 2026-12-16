using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ZeroEngine.PlayerRouting.Tests
{
    public class PlayerRouteSelectorTests
    {
        private static PlayerRouteEndpoints CreateEndpoints()
        {
            return new PlayerRouteEndpoints(
                directOrigin: "https://game-direct.zerogamestudio.com",
                edgeOrigin: "https://game-edge.zerogamestudio.com",
                allowedLogicalOrigins: new[]
                {
                    "https://zerogamestudio.com",
                    "https://upload.zerogamestudio.com"
                });
        }

        private static PlayerRouteSelector CreateSelector(
            string regionIsoCode,
            ref TimeSpan clock,
            Func<TimeSpan> clockFunc,
            TimeSpan? cooldown = null,
            TimeSpan? minBudget = null,
            TimeSpan? probeLease = null)
        {
            PlayerRouteSelectorOptions options = new PlayerRouteSelectorOptions(CreateEndpoints())
            {
                RegionIsoCodeProvider = () => regionIsoCode,
                MonotonicClock = clockFunc,
                CooldownDuration = cooldown ?? TimeSpan.FromSeconds(60),
                MinimumFailoverBudget = minBudget ?? TimeSpan.FromMilliseconds(500),
                ProbeLeaseTimeout = probeLease ?? TimeSpan.FromSeconds(60)
            };
            return new PlayerRouteSelector(options);
        }

        [Test]
        public void InitialPreferredLane_UsesRegionIsoCodeAndDefaultsToEdgeOnOtherOrError()
        {
            Assert.AreEqual(PlayerRouteLane.Direct, PlayerRouteSelector.ResolveInitialPreferredLane(() => "CN"));
            Assert.AreEqual(PlayerRouteLane.Direct, PlayerRouteSelector.ResolveInitialPreferredLane(() => " cn "));
            Assert.AreEqual(PlayerRouteLane.Edge, PlayerRouteSelector.ResolveInitialPreferredLane(() => "US"));
            Assert.AreEqual(PlayerRouteLane.Edge, PlayerRouteSelector.ResolveInitialPreferredLane(() => "JP"));
            Assert.AreEqual(PlayerRouteLane.Edge, PlayerRouteSelector.ResolveInitialPreferredLane(() => "HK"));
            Assert.AreEqual(PlayerRouteLane.Edge, PlayerRouteSelector.ResolveInitialPreferredLane(() => ""));
            Assert.AreEqual(PlayerRouteLane.Edge, PlayerRouteSelector.ResolveInitialPreferredLane(() => null));
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteSelector.ResolveInitialPreferredLane(() => throw new InvalidOperationException("bad locale")));
        }

        [Test]
        public void Endpoints_RewritesAllowlistedLogicalOriginsAndRefusesCosOrExternalUrls()
        {
            PlayerRouteEndpoints endpoints = CreateEndpoints();

            Uri logicalLeaderboard = new Uri("https://zerogamestudio.com/api/v1/leaderboards/pob/catalog/production?limit=25&token=a%2Fb%2Bc");
            Assert.IsTrue(endpoints.TryRewriteUri(logicalLeaderboard, PlayerRouteLane.Direct, out Uri directUri));
            Assert.AreEqual(
                "https://game-direct.zerogamestudio.com/api/v1/leaderboards/pob/catalog/production?limit=25&token=a%2Fb%2Bc",
                directUri.AbsoluteUri);

            Assert.IsTrue(endpoints.TryRewriteUri(logicalLeaderboard, PlayerRouteLane.Edge, out Uri edgeUri));
            Assert.AreEqual(
                "https://game-edge.zerogamestudio.com/api/v1/leaderboards/pob/catalog/production?limit=25&token=a%2Fb%2Bc",
                edgeUri.AbsoluteUri);

            Uri legacyUpload = new Uri("https://upload.zerogamestudio.com/events");
            Assert.IsTrue(endpoints.TryRewriteUri(legacyUpload, PlayerRouteLane.Edge, out Uri edgeEvents));
            Assert.AreEqual("https://game-edge.zerogamestudio.com/events", edgeEvents.AbsoluteUri);

            Uri cosPresigned = new Uri("https://zgs-feedback-1250000000.cos.ap-shanghai.myqcloud.com/pob/abc.zip?q-sign-algorithm=sha1&q-signature=deadbeef");
            Assert.IsFalse(endpoints.TryRewriteUri(cosPresigned, PlayerRouteLane.Edge, out Uri rewrittenCos));
            Assert.IsNull(rewrittenCos);
            Assert.Throws<InvalidOperationException>(() => endpoints.RewriteUri(cosPresigned, PlayerRouteLane.Direct));

            Uri httpUri = new Uri("http://zerogamestudio.com/events");
            Assert.IsFalse(endpoints.TryRewriteUri(httpUri, PlayerRouteLane.Direct, out _));

            Uri customPortUri = new Uri("https://zerogamestudio.com:8443/events");
            Assert.IsFalse(endpoints.TryRewriteUri(customPortUri, PlayerRouteLane.Direct, out _));

            Uri userInfoUri = new Uri("https://user:pass@zerogamestudio.com/events");
            Assert.IsFalse(endpoints.TryRewriteUri(userInfoUri, PlayerRouteLane.Direct, out _));

            Uri doubleSlashPath = new Uri("https://zerogamestudio.com//evil.example/hijack");
            Assert.IsTrue(endpoints.TryRewriteUri(doubleSlashPath, PlayerRouteLane.Edge, out Uri safeDoubleSlash));
            Assert.AreEqual("game-edge.zerogamestudio.com", safeDoubleSlash.Host);
        }

        [Test]
        public void Endpoints_ValidatesStrictHttpsOriginContracts()
        {
            Assert.Throws<ArgumentException>(() => new PlayerRouteEndpoints("http://game-direct.zerogamestudio.com", "https://game-edge.zerogamestudio.com"));
            Assert.Throws<ArgumentException>(() => new PlayerRouteEndpoints("https://game-direct.zerogamestudio.com:8443", "https://game-edge.zerogamestudio.com"));
            Assert.Throws<ArgumentException>(() => new PlayerRouteEndpoints("https://game-direct.zerogamestudio.com/path", "https://game-edge.zerogamestudio.com"));
            Assert.Throws<ArgumentException>(() => new PlayerRouteEndpoints("https://same.zerogamestudio.com", "https://SAME.zerogamestudio.com"));
            Assert.Throws<ArgumentException>(() => new PlayerRouteEndpoints("https://user@game-direct.zerogamestudio.com", "https://game-edge.zerogamestudio.com"));
        }

        [Test]
        public void CooldownAndSingleRecoveryProbe_AllowsOnlyOneProbeWhilePeersStayOnBackup()
        {
            TimeSpan now = TimeSpan.FromSeconds(100);
            PlayerRouteSelector selector = CreateSelector("CN", ref now, () => now);

            PlayerRouteSelection first = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Direct, first.Lane);
            Assert.IsFalse(first.IsRecoveryProbe);
            Assert.AreEqual(1, first.AttemptNumber);

            // Preferred fails -> 60s cooldown starts for leaderboards only.
            Assert.IsTrue(selector.TryFailover(
                first,
                PlayerRouteOutcome.TransportError(confirmedUnsent: true),
                TimeSpan.FromSeconds(5),
                out PlayerRouteSelection failover));
            Assert.AreEqual(PlayerRouteLane.Edge, failover.Lane);
            Assert.AreEqual(2, failover.AttemptNumber);
            Assert.IsFalse(failover.IsRecoveryProbe);

            // During cooldown (T+59s): leaderboards uses backup, analytics remains on preferred.
            now = TimeSpan.FromSeconds(159);
            PlayerRouteSelection duringCooldown = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Edge, duringCooldown.Lane);
            Assert.IsFalse(duringCooldown.IsRecoveryProbe);

            PlayerRouteSelection analyticsSelect = selector.Select("analytics", "events", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            Assert.AreEqual(PlayerRouteLane.Direct, analyticsSelect.Lane);

            // Cooldown expires at T+60s -> first request becomes single recovery probe on Direct.
            now = TimeSpan.FromSeconds(160);
            PlayerRouteSelection probe = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Direct, probe.Lane);
            Assert.IsTrue(probe.IsRecoveryProbe);

            // Concurrent requests while probe is in-flight remain on healthy backup (Edge).
            PlayerRouteSelection concurrent1 = selector.Select("leaderboards", "submit", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            PlayerRouteSelection concurrent2 = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Edge, concurrent1.Lane);
            Assert.IsFalse(concurrent1.IsRecoveryProbe);
            Assert.AreEqual(PlayerRouteLane.Edge, concurrent2.Lane);
            Assert.IsFalse(concurrent2.IsRecoveryProbe);

            // Probe succeeds -> cooldown cleared, subsequent requests return to Direct.
            selector.Report(probe, PlayerRouteOutcome.Succeeded());
            PlayerRouteSelection afterRecovery = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Direct, afterRecovery.Lane);
            Assert.IsFalse(afterRecovery.IsRecoveryProbe);
        }

        [Test]
        public void FailedOrCancelledRecoveryProbe_RestartsCooldownOrReleasesGate()
        {
            TimeSpan now = TimeSpan.FromSeconds(10);
            PlayerRouteSelector selector = CreateSelector("US", ref now, () => now);
            Assert.AreEqual(PlayerRouteLane.Edge, selector.PreferredLane);

            // Edge fails -> 60s cooldown (until T=70).
            PlayerRouteSelection initial = selector.Select("analytics", "upload", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            selector.Report(initial, PlayerRouteOutcome.EdgeFault(522, confirmedUnsent: true));

            // Cooldown expires at T=70 -> probe on Edge, then cancelled -> next request probes immediately.
            now = TimeSpan.FromSeconds(70);
            PlayerRouteSelection cancelledProbe = selector.Select("analytics", "upload", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            Assert.AreEqual(PlayerRouteLane.Edge, cancelledProbe.Lane);
            Assert.IsTrue(cancelledProbe.IsRecoveryProbe);
            selector.Report(cancelledProbe, PlayerRouteOutcome.Cancelled());

            PlayerRouteSelection secondProbe = selector.Select("analytics", "upload", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            Assert.AreEqual(PlayerRouteLane.Edge, secondProbe.Lane);
            Assert.IsTrue(secondProbe.IsRecoveryProbe);

            // Second probe fails with EdgeChallenge -> failover to Direct and cooldown restarts until T=130.
            Assert.IsTrue(selector.TryFailover(
                secondProbe,
                PlayerRouteOutcome.EdgeChallenge(403),
                TimeSpan.FromSeconds(10),
                out PlayerRouteSelection backup));
            Assert.AreEqual(PlayerRouteLane.Direct, backup.Lane);
            Assert.AreEqual(2, backup.AttemptNumber);

            now = TimeSpan.FromSeconds(129);
            PlayerRouteSelection stillCooling = selector.Select("analytics", "upload", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            Assert.AreEqual(PlayerRouteLane.Direct, stillCooling.Lane);
            Assert.IsFalse(stillCooling.IsRecoveryProbe);
        }

        [Test]
        public void ProbeLeaseExpiry_PreventsPermanentStarvationIfCallerDropsProbe()
        {
            TimeSpan now = TimeSpan.FromSeconds(0);
            PlayerRouteSelector selector = CreateSelector(
                "CN",
                ref now,
                () => now,
                cooldown: TimeSpan.FromSeconds(60),
                probeLease: TimeSpan.FromSeconds(30));

            PlayerRouteSelection s1 = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            selector.Report(s1, PlayerRouteOutcome.Timeout());

            now = TimeSpan.FromSeconds(60);
            PlayerRouteSelection leakedProbe = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.IsTrue(leakedProbe.IsRecoveryProbe);

            now = TimeSpan.FromSeconds(89);
            Assert.AreEqual(PlayerRouteLane.Edge, selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);

            // After lease expires at T=90, selector allows a new recovery probe.
            now = TimeSpan.FromSeconds(90);
            PlayerRouteSelection nextProbe = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Direct, nextProbe.Lane);
            Assert.IsTrue(nextProbe.IsRecoveryProbe);
        }

        [Test]
        public void FailoverMatrix_EnforcesNeverFailoverRulesAndReplaySafety()
        {
            TimeSpan now = TimeSpan.FromSeconds(10);
            PlayerRouteSelector selector = CreateSelector("CN", ref now, () => now);
            TimeSpan budget = TimeSpan.FromSeconds(10);

            // Never failover: 429, 413, BusinessRejection, OriginOrUnknown5xx, Cancelled, Succeeded.
            PlayerRouteOutcome[] neverFailover =
            {
                PlayerRouteOutcome.RateLimited429(),
                PlayerRouteOutcome.PayloadTooLarge413(),
                PlayerRouteOutcome.BusinessRejection(403),
                PlayerRouteOutcome.OriginOrUnknown5xx(502),
                PlayerRouteOutcome.Cancelled(),
                PlayerRouteOutcome.Succeeded(200)
            };

            foreach (PlayerRouteOutcome outcome in neverFailover)
            {
                PlayerRouteSelection sel = selector.Select("svc-never", "op", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
                Assert.IsFalse(
                    selector.TryFailover(sel, outcome, budget, out _),
                    $"Outcome {outcome.Kind} must never trigger failover.");
            }

            // None of the never-failover outcomes should have put Direct into cooldown.
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                selector.Select("svc-never", "op", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);

            // Timeout on NonIdempotentOrUnknown (not confirmed unsent): MUST NOT failover immediately (proxy_ignore_client_abort).
            PlayerRouteSelection nonIdempotentTimeout = selector.Select("svc-write", "upload", PlayerRouteReplayPolicy.NonIdempotentOrUnknown);
            Assert.IsFalse(selector.TryFailover(nonIdempotentTimeout, PlayerRouteOutcome.Timeout(confirmedUnsent: false), budget, out _));

            // Confirmed unsent TransportError / Timeout on NonIdempotentOrUnknown: MAY failover once.
            PlayerRouteSelection unsentConnect = selector.Select("svc-unsent", "upload", PlayerRouteReplayPolicy.NonIdempotentOrUnknown);
            Assert.IsTrue(selector.TryFailover(unsentConnect, PlayerRouteOutcome.TransportError(confirmedUnsent: true), budget, out PlayerRouteSelection unsentBackup));
            Assert.AreEqual(PlayerRouteLane.Edge, unsentBackup.Lane);

            // Confirmed EdgeChallenge on NonIdempotentOrUnknown: MAY failover once (blocked before origin).
            PlayerRouteSelection challenge = selector.Select("svc-challenge", "upload", PlayerRouteReplayPolicy.NonIdempotentOrUnknown);
            Assert.IsTrue(selector.TryFailover(challenge, PlayerRouteOutcome.EdgeChallenge(403), budget, out _));

            // Timeout on ReadOnlyIdempotent & WriteWithSharedIdempotency: MAY failover once.
            PlayerRouteSelection readTimeout = selector.Select("svc-read", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.IsTrue(selector.TryFailover(readTimeout, PlayerRouteOutcome.Timeout(confirmedUnsent: false), budget, out _));

            PlayerRouteSelection idempotentWriteTimeout = selector.Select("svc-idemp", "submit", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            Assert.IsTrue(selector.TryFailover(idempotentWriteTimeout, PlayerRouteOutcome.Timeout(confirmedUnsent: false), budget, out _));

            // DeferFailoverToNextRetry: never fails over immediately, but still records cooldown for next queue retry.
            PlayerRouteSelection deferred = selector.Select("svc-defer", "events", PlayerRouteReplayPolicy.DeferFailoverToNextRetry);
            Assert.IsFalse(selector.TryFailover(deferred, PlayerRouteOutcome.TransportError(confirmedUnsent: true), budget, out _));
            PlayerRouteSelection nextQueueRetry = selector.Select("svc-defer", "events", PlayerRouteReplayPolicy.DeferFailoverToNextRetry);
            Assert.AreEqual(PlayerRouteLane.Edge, nextQueueRetry.Lane);
        }

        [Test]
        public void TryFailover_EnforcesMaxTwoAttemptsSingleUseAndRemainingBudget()
        {
            TimeSpan now = TimeSpan.FromSeconds(5);
            PlayerRouteSelector selector = CreateSelector("CN", ref now, () => now, minBudget: TimeSpan.FromMilliseconds(500));

            // Insufficient remaining budget blocks failover.
            PlayerRouteSelection lowBudget = selector.Select("svc-budget", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.IsFalse(selector.TryFailover(lowBudget, PlayerRouteOutcome.TransportError(true), TimeSpan.FromMilliseconds(499), out _));
            Assert.IsFalse(selector.TryFailover(lowBudget, PlayerRouteOutcome.TransportError(true), TimeSpan.Zero, out _));

            // Valid failover succeeds once, rejects duplicate call on attempt 1, and rejects attempt 2 failover.
            PlayerRouteSelection attempt1 = selector.Select("svc-cap", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.IsTrue(selector.TryFailover(attempt1, PlayerRouteOutcome.TransportError(true), TimeSpan.FromMilliseconds(500), out PlayerRouteSelection attempt2));
            Assert.AreEqual(2, attempt2.AttemptNumber);
            Assert.AreEqual(PlayerRouteLane.Edge, attempt2.Lane);

            Assert.IsFalse(selector.TryFailover(attempt1, PlayerRouteOutcome.TransportError(true), TimeSpan.FromSeconds(10), out _));
            Assert.IsFalse(selector.TryFailover(attempt2, PlayerRouteOutcome.TransportError(true), TimeSpan.FromSeconds(10), out _));
        }

        [Test]
        public void NotifyNetworkChanged_ResetsCooldownAndIgnoresStaleGenerationReports()
        {
            TimeSpan now = TimeSpan.FromSeconds(10);
            PlayerRouteSelector selector = CreateSelector("CN", ref now, () => now);

            PlayerRouteSelection staleAttempt = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(1, staleAttempt.NetworkGeneration);

            // Put preferred lane in cooldown on gen 1.
            PlayerRouteSelection gen1Fail = selector.Select("leaderboards", "submit", PlayerRouteReplayPolicy.WriteWithSharedIdempotency);
            selector.Report(gen1Fail, PlayerRouteOutcome.TransportError(true));
            Assert.AreEqual(PlayerRouteLane.Edge, selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);

            // Network changes -> gen 2 starts fresh on Direct.
            selector.NotifyNetworkChanged();
            Assert.AreEqual(2, selector.NetworkGeneration);
            Assert.AreEqual(PlayerRouteLane.Direct, selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);

            // Late failure report from gen 1 must not poison gen 2.
            selector.Report(staleAttempt, PlayerRouteOutcome.TransportError(true));
            Assert.AreEqual(PlayerRouteLane.Direct, selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);
        }

        [Test]
        public void BackupFailureDuringPreferredCooldown_AllowsAttemptTwoOnPreferredAndRecoversOnSuccess()
        {
            TimeSpan now = TimeSpan.FromSeconds(10);
            PlayerRouteSelector selector = CreateSelector("CN", ref now, () => now);

            PlayerRouteSelection preferredFail = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            selector.Report(preferredFail, PlayerRouteOutcome.TransportError(true));

            now = TimeSpan.FromSeconds(25);
            PlayerRouteSelection backupAttempt = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            Assert.AreEqual(PlayerRouteLane.Edge, backupAttempt.Lane);

            Assert.IsTrue(selector.TryFailover(
                backupAttempt,
                PlayerRouteOutcome.EdgeFault(530, confirmedUnsent: true),
                TimeSpan.FromSeconds(5),
                out PlayerRouteSelection directFallback));
            Assert.AreEqual(PlayerRouteLane.Direct, directFallback.Lane);
            Assert.AreEqual(2, directFallback.AttemptNumber);

            selector.Report(directFallback, PlayerRouteOutcome.Succeeded(200));
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent).Lane);
        }

        [Test]
        public void ConcurrentSelectAndReport_RemainsThreadSafeWithSingleProbeInvariant()
        {
            TimeSpan now = TimeSpan.FromSeconds(0);
            PlayerRouteSelector selector = CreateSelector("CN", ref now, () => now);

            PlayerRouteSelection init = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            selector.Report(init, PlayerRouteOutcome.TransportError(true));

            now = TimeSpan.FromSeconds(60);
            PlayerRouteSelection[] results = new PlayerRouteSelection[32];
            Parallel.For(0, results.Length, i =>
            {
                results[i] = selector.Select("leaderboards", "catalog", PlayerRouteReplayPolicy.ReadOnlyIdempotent);
            });

            int probeCount = 0;
            int backupCount = 0;
            foreach (PlayerRouteSelection selection in results)
            {
                if (selection.IsRecoveryProbe)
                {
                    probeCount++;
                    Assert.AreEqual(PlayerRouteLane.Direct, selection.Lane);
                }
                else
                {
                    backupCount++;
                    Assert.AreEqual(PlayerRouteLane.Edge, selection.Lane);
                }
            }

            Assert.AreEqual(1, probeCount);
            Assert.AreEqual(results.Length - 1, backupCount);
        }

        [Test]
        public void HttpOutcomeClassifier_SeparatesEdgeChallengesAnd52xFromOrigin5xxAndLimits()
        {
            Assert.AreEqual(
                PlayerRouteOutcomeKind.EdgeChallenge,
                PlayerRouteHttpOutcomeClassifier.Classify(
                    true, false, false, 403, "text/html; charset=UTF-8",
                    "<!DOCTYPE html><title>Just a moment...</title>", "challenge").Kind);

            PlayerRouteOutcome cf522 = PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 522);
            Assert.AreEqual(PlayerRouteOutcomeKind.EdgeFault, cf522.Kind);
            Assert.IsTrue(cf522.ConfirmedUnsent);

            PlayerRouteOutcome cf524 = PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 524);
            Assert.AreEqual(PlayerRouteOutcomeKind.EdgeFault, cf524.Kind);
            Assert.IsFalse(cf524.ConfirmedUnsent);

            Assert.AreEqual(
                PlayerRouteOutcomeKind.OriginOrUnknown5xx,
                PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 502).Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.OriginOrUnknown5xx,
                PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 500).Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.RateLimited429,
                PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 429).Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.PayloadTooLarge413,
                PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 413).Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.Timeout,
                PlayerRouteHttpOutcomeClassifier.Classify(true, false, false, 408).Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.BusinessRejection,
                PlayerRouteHttpOutcomeClassifier.Classify(
                    true, false, false, 403, "application/json", "{\"error\":\"unsupported_build\"}",
                    hasVerifiedOriginMarker: true, hasKnownOriginCode: true).Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.EdgeFault,
                PlayerRouteHttpOutcomeClassifier.Classify(
                    true, false, false, 404, "text/html", "<html>404 Not Found</html>").Kind);
            Assert.AreEqual(
                PlayerRouteOutcomeKind.Cancelled,
                PlayerRouteHttpOutcomeClassifier.Classify(true, false, true, 0).Kind);
        }

        [Test]
        public void RegionHeuristic_RespectsExplicitOverridesReliableIsoAndSimplifiedChineseUtc8WeakHint()
        {
            // Explicit overrides always win regardless of OS region/language.
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.ForceDirect,
                    () => "US",
                    () => "en-US",
                    () => TimeSpan.FromHours(-8)));
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.ForceEdge,
                    () => "CN",
                    () => "zh-Hans",
                    () => TimeSpan.FromHours(8)));

            // Reliable ISO region always beats weak hints (e.g. zh-Hans player in SG/TW/US stays Edge).
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "CN",
                    () => "en-US",
                    () => TimeSpan.Zero));
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "SG",
                    () => "zh-Hans",
                    () => TimeSpan.FromHours(8)));
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "TW",
                    () => "zh-Hant",
                    () => TimeSpan.FromHours(8)));

            // Unreliable/invariant ISO ("IV", "", null, "001", throwing) falls back to Simplified Chinese + UTC+8.
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "IV",
                    () => "zh-Hans-CN",
                    () => TimeSpan.FromHours(8)));
            Assert.AreEqual(
                PlayerRouteLane.Direct,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => throw new InvalidOperationException("il2cpp invariant"),
                    () => "ChineseSimplified",
                    () => TimeSpan.FromHours(8)));

            // Traditional Chinese or non-UTC+8 or English under "IV" defaults to Edge.
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "IV",
                    () => "zh-Hant",
                    () => TimeSpan.FromHours(8)));
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "IV",
                    () => "zh-Hans",
                    () => TimeSpan.FromHours(9)));
            Assert.AreEqual(
                PlayerRouteLane.Edge,
                PlayerRouteRegionHeuristic.ResolvePreferredLane(
                    PlayerRouteRegionMode.Auto,
                    () => "IV",
                    () => "en-US",
                    () => TimeSpan.FromHours(8)));
        }

        [Test]
        public void EnvironmentServiceKeys_IsolateEnvironmentsAndRejectInvalidNames()
        {
            Assert.AreEqual("production:events", PlayerRouteEnvironment.BuildServiceKey(null, "events"));
            Assert.AreEqual("canary:upload_control", PlayerRouteEnvironment.BuildServiceKey("Canary", "upload_control"));
            Assert.AreEqual("staging:leaderboard_runs", PlayerRouteEnvironment.BuildServiceKey("staging", "staging:leaderboard_runs"));
            Assert.Throws<ArgumentException>(() => PlayerRouteEnvironment.Normalize("prod/evil"));
            Assert.Throws<ArgumentException>(() => PlayerRouteEnvironment.BuildServiceKey("production", " "));
        }

        [Test]
        public void BudgetPolicy_ReservesSecondHopSliceOnAttempt1WhenFailoverIsAllowed()
        {
            TimeSpan minFailover = TimeSpan.FromMilliseconds(500);

            // 6s catalog budget: attempt 1 gets 3s, leaving 3s for attempt 2.
            Assert.AreEqual(
                3,
                PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    TimeSpan.FromSeconds(6), attemptNumber: 1, canFailover: true, minFailover));
            Assert.AreEqual(
                3,
                PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    TimeSpan.FromSeconds(3), attemptNumber: 2, canFailover: false, minFailover));

            // 15s run/events budget: attempt 1 gets 9s, leaving 6s for attempt 2.
            Assert.AreEqual(
                9,
                PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    TimeSpan.FromSeconds(15), attemptNumber: 1, canFailover: true, minFailover));

            // When failover is disabled (ExactSignedUrl / DeferFailoverToNextRetry), attempt 1 gets full budget.
            Assert.AreEqual(
                15,
                PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    TimeSpan.FromSeconds(15), attemptNumber: 1, canFailover: false, minFailover));

            // Tiny 1s remaining budget clamps to minAttemptSeconds.
            Assert.AreEqual(
                1,
                PlayerRouteBudgetPolicy.ComputeAttemptTimeoutSeconds(
                    TimeSpan.FromSeconds(1), attemptNumber: 1, canFailover: true, minFailover));
        }
    }
}
