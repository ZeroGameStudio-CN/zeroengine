using System;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.Networking;
using ZeroEngine.Leaderboards.Catalog;
using ZeroEngine.Leaderboards.Unity;
using ZeroEngine.PlayerRouting;

namespace ZeroEngine.Leaderboards.Tests.Unity
{
    public sealed class UnityWebRequestCatalogTransportTests
    {
        [Test]
        public void CreateCatalogRequest_EnforcesUnauthenticatedNoRedirectBoundedSingleETag()
        {
            using var transport = new UnityWebRequestCatalogTransport("https://fixture.invalid/api/lb/");
            using var req = transport.CreateCatalogRequest("production", "\"rev1\"");
            Assert.That(req.url, Is.EqualTo("https://fixture.invalid/api/lb/v1/catalog/production"));
            Assert.That(req.method, Is.EqualTo("GET"));
            Assert.That(req.timeout, Is.EqualTo(UnityWebRequestCatalogTransport.DefaultTimeoutSeconds));
            Assert.That(req.redirectLimit, Is.EqualTo(0));
            Assert.That(req.GetRequestHeader("Accept"), Is.EqualTo("application/json"));
            Assert.That(req.GetRequestHeader("If-None-Match"), Is.EqualTo("\"rev1\""));
            Assert.That(req.GetRequestHeader("Authorization"), Is.Null);
            Assert.That(req.downloadHandler, Is.InstanceOf<UnityWebRequestCatalogTransport.BoundedUtf8DownloadHandler>());

            // Invalid wildcard or list ETag must never be forwarded.
            using var wildcardReq = transport.CreateCatalogRequest("test", "*");
            Assert.That(wildcardReq.GetRequestHeader("If-None-Match"), Is.Null);
            using var listReq = transport.CreateCatalogRequest("test", "\"a\", \"b\"");
            Assert.That(listReq.GetRequestHeader("If-None-Match"), Is.Null);
        }

        [Test]
        public void BoundedUtf8DownloadHandler_ExactLimitOneByteOverAndInvalidUtf8()
        {
            var receiveData = typeof(UnityWebRequestCatalogTransport.BoundedUtf8DownloadHandler)
                .GetMethod("ReceiveData", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(receiveData, Is.Not.Null);

            // Exact limit succeeds across multiple chunks.
            using (var exact = new UnityWebRequestCatalogTransport.BoundedUtf8DownloadHandler(10))
            {
                byte[] c1 = Encoding.UTF8.GetBytes("12345");
                byte[] c2 = Encoding.UTF8.GetBytes("67890");
                Assert.That((bool)receiveData.Invoke(exact, new object[] { c1, c1.Length }), Is.True);
                Assert.That((bool)receiveData.Invoke(exact, new object[] { c2, c2.Length }), Is.True);
                Assert.That(exact.ExceededLimit, Is.False);
                Assert.That(exact.TryDecodeUtf8Strict(out string decoded), Is.True);
                Assert.That(decoded, Is.EqualTo("1234567890"));
            }

            // One byte over limit aborts immediately and refuses decoding prefix.
            using (var over = new UnityWebRequestCatalogTransport.BoundedUtf8DownloadHandler(10))
            {
                byte[] c1 = Encoding.UTF8.GetBytes("1234567890");
                byte[] c2 = Encoding.UTF8.GetBytes("X");
                Assert.That((bool)receiveData.Invoke(over, new object[] { c1, c1.Length }), Is.True);
                Assert.That((bool)receiveData.Invoke(over, new object[] { c2, c2.Length }), Is.False);
                Assert.That(over.ExceededLimit, Is.True);
                Assert.That(over.TryDecodeUtf8Strict(out _), Is.False);
            }

            // Invalid UTF-8 bytes fail strict decoding instead of producing replacement chars.
            using (var badUtf8 = new UnityWebRequestCatalogTransport.BoundedUtf8DownloadHandler(16))
            {
                byte[] bad = { 0x7b, 0xff, 0xfe, 0x7d };
                Assert.That((bool)receiveData.Invoke(badUtf8, new object[] { bad, bad.Length }), Is.True);
                Assert.That(badUtf8.TryDecodeUtf8Strict(out _), Is.False);
            }
        }

        [Test]
        public async Task FetchCatalogAsync_PreCancelledAndDisposedFailClosedWithoutNetwork()
        {
            using var transport = new UnityWebRequestCatalogTransport("https://fixture.invalid/api/lb");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.ThrowsAsync<TaskCanceledException>(async () =>
                await transport.FetchCatalogAsync("production", null, cts.Token));

            var invalidCh = await transport.FetchCatalogAsync("other", null);
            Assert.That(invalidCh.Status, Is.EqualTo(LeaderboardCatalogFetchStatus.Failed));
            Assert.That(invalidCh.Reason, Is.EqualTo("invalid_channel"));

            transport.Dispose();
            var afterDispose = await transport.FetchCatalogAsync("production", null);
            Assert.That(afterDispose.Status, Is.EqualTo(LeaderboardCatalogFetchStatus.Failed));
            Assert.That(afterDispose.Reason, Is.EqualTo("transport_disposed"));
        }

        [Test]
        public void CreateCatalogRequest_WithPlayerRouteSelector_RewritesAllowlistedLogicalOriginByRegion()
        {
            var endpoints = new PlayerRouteEndpoints(
                "https://game-direct.zerogamestudio.com",
                "https://game-edge.zerogamestudio.com",
                new[] { "https://zerogamestudio.com" });

            var cnSelector = new PlayerRouteSelector(new PlayerRouteSelectorOptions(endpoints)
            {
                RegionIsoCodeProvider = () => "CN"
            });
            using (var cnTransport = new UnityWebRequestCatalogTransport("https://zerogamestudio.com/api/pob-leaderboards", routeSelector: cnSelector))
            using (var cnReq = cnTransport.CreateCatalogRequest("production", "\"r1\""))
            {
                Assert.That(cnReq.url, Is.EqualTo("https://game-direct.zerogamestudio.com/api/pob-leaderboards/v1/catalog/production"));
            }

            var jpSelector = new PlayerRouteSelector(new PlayerRouteSelectorOptions(endpoints)
            {
                RegionIsoCodeProvider = () => "JP"
            });
            using (var jpTransport = new UnityWebRequestCatalogTransport("https://zerogamestudio.com/api/pob-leaderboards", routeSelector: jpSelector))
            using (var jpReq = jpTransport.CreateCatalogRequest("test", null))
            {
                Assert.That(jpReq.url, Is.EqualTo("https://game-edge.zerogamestudio.com/api/pob-leaderboards/v1/catalog/test"));
            }

            // Unlisted endpoint stays untouched (fail-closed).
            using (var unlisted = new UnityWebRequestCatalogTransport("https://fixture.invalid/api/lb", routeSelector: jpSelector))
            using (var req = unlisted.CreateCatalogRequest("production", null))
            {
                Assert.That(req.url, Is.EqualTo("https://fixture.invalid/api/lb/v1/catalog/production"));
            }
        }
    }
}
