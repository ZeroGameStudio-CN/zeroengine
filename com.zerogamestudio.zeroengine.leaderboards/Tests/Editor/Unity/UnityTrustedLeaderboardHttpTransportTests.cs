using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.Networking;
using ZeroEngine.Leaderboards.Trusted;
using ZeroEngine.Leaderboards.Unity;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZeroEngine.Leaderboards.Unity.Tests.Editor
{
    [TestFixture]
    public sealed class UnityTrustedLeaderboardHttpTransportTests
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

        [Test]
        public void CreateRequest_SetsSecurityHeadersAndRewritesViaPlayerRoutingHub()
        {
            var endpoints = new PlayerRouteEndpoints(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                new[] { "https://lb.zerogamestudio.com" });
            var selector = new PlayerRouteSelector(new PlayerRouteSelectorOptions(endpoints)
            {
                RegionIsoCodeProvider = () => "CN"
            });

            using var transport = new UnityTrustedLeaderboardHttpTransport(
                "https://lb.zerogamestudio.com",
                routeSelector: selector);

            using UnityWebRequest startReq = transport.CreateRequest(
                "/v1/runs",
                "{\"clientRunId\":\"abc\"}",
                token: null,
                roomFlowVersion: LeaderboardRunStart.NativeRoomFlowVersion);

            Assert.AreEqual("https://game-direct.zerogamestudio.com/v1/runs", startReq.url);
            Assert.AreEqual("POST", startReq.method);
            Assert.AreEqual(0, startReq.redirectLimit);
            Assert.AreEqual("application/json", startReq.GetRequestHeader("Content-Type"));
            Assert.AreEqual("2", startReq.GetRequestHeader(UnityTrustedLeaderboardHttpTransport.DefaultRoomFlowHeaderName));
            Assert.IsNull(startReq.GetRequestHeader("Authorization"));

            using UnityWebRequest statusReq = transport.CreateRequest(
                "/v1/runs/123",
                body: null,
                token: "tok-64",
                roomFlowVersion: 0);

            Assert.AreEqual("GET", statusReq.method);
            Assert.AreEqual("Bearer tok-64", statusReq.GetRequestHeader("Authorization"));
            Assert.IsNull(statusReq.GetRequestHeader(UnityTrustedLeaderboardHttpTransport.DefaultRoomFlowHeaderName));
        }

        [Test]
        public void ClassifyRunAttempt_EnforcesC1OriginHeaderAndProtectsAgainstCloudflareChallenge()
        {
            var origin403 = new PlayerRouteHttpAttemptSnapshot(
                UnityWebRequest.Result.ProtocolError,
                403,
                bodyText: "{\"error\":\"board_unavailable\"}",
                headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = "application/json",
                    [TrustedLeaderboardRequestRejected.OriginHeaderName] = TrustedLeaderboardRequestRejected.OriginHeaderVersion
                });
            PlayerRouteOutcome originOutcome = UnityTrustedLeaderboardHttpTransport.ClassifyRunAttempt(origin403);
            Assert.AreEqual(PlayerRouteOutcomeKind.BusinessRejection, originOutcome.Kind);

            var cfChallenge403 = new PlayerRouteHttpAttemptSnapshot(
                UnityWebRequest.Result.ProtocolError,
                403,
                bodyText: "<!doctype html><html>cf challenge</html>",
                headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = "text/html",
                    ["cf-mitigated"] = "challenge"
                });
            PlayerRouteOutcome edgeOutcome = UnityTrustedLeaderboardHttpTransport.ClassifyRunAttempt(cfChallenge403);
            Assert.AreEqual(PlayerRouteOutcomeKind.EdgeChallenge, edgeOutcome.Kind);

            var redirect302 = new PlayerRouteHttpAttemptSnapshot(
                UnityWebRequest.Result.ProtocolError,
                302,
                bodyText: string.Empty);
            Assert.AreEqual(PlayerRouteOutcomeKind.EdgeFault, UnityTrustedLeaderboardHttpTransport.ClassifyRunAttempt(redirect302).Kind);

            var oversized = new PlayerRouteHttpAttemptSnapshot(
                UnityWebRequest.Result.ConnectionError,
                200,
                exceededResponseLimit: true);
            Assert.AreEqual(PlayerRouteOutcomeKind.PayloadTooLarge413, UnityTrustedLeaderboardHttpTransport.ClassifyRunAttempt(oversized).Kind);
        }

        [Test]
        public void Constructor_RejectsNonHttpsEndpoints()
        {
            Assert.Throws<ArgumentException>(() => new UnityTrustedLeaderboardHttpTransport("http://lb.zerogamestudio.com"));
            Assert.Throws<ArgumentException>(() => new UnityTrustedLeaderboardHttpTransport("https://user:pass@lb.zerogamestudio.com"));
            Assert.Throws<ArgumentException>(() => new UnityTrustedLeaderboardHttpTransport("https://lb.zerogamestudio.com?foo=1"));
        }
    }
}
