using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.Networking;
using UnityEngine.TestTools;
using ZeroEngine.PlayerRouting;
using ZeroEngine.PlayerRouting.Unity;

namespace ZGS.Analytics.Tests.Editor
{
    public sealed class AnalyticsBatchRoutingTests
    {
        private static PlayerRouteHttpRequestSpec Request()
        {
            return RoutedUnityBatchHttpClient.CreateRequestSpec(new BatchHttpRequest(
                "https://analytics.example.test/events/v2/batch", "fixture", new byte[] { 1 }, false, 1));
        }

        private static PlayerRouteHttpAttemptSnapshot Response(int status, string type = "application/json",
            string body = "{}", string mitigation = null, string retryAfter = null)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Content-Type"] = type,
                ["cf-mitigated"] = mitigation,
                ["Retry-After"] = retryAfter,
            };
            return new PlayerRouteHttpAttemptSnapshot(
                status < 400 ? UnityWebRequest.Result.Success : UnityWebRequest.Result.ProtocolError,
                status, bodyText: body, headers: headers);
        }

        private static PlayerRouteSelector Selector(string region = "CN")
        {
            var endpoints = new PlayerRouteEndpoints("https://direct.example.test", "https://edge.example.test",
                new[] { "https://analytics.example.test" });
            return new PlayerRouteSelector(new PlayerRouteSelectorOptions(endpoints)
            {
                RegionIsoCodeProvider = () => region,
                MonotonicClock = () => TimeSpan.Zero,
            });
        }

        [TestCase("CN", "text/html; charset=utf-8", "blocked", null)]
        [TestCase("US", "application/json", "  <!DOCTYPE html><html>", null)]
        [TestCase("CN", "application/json", "{}", "Challenge")]
        [TestCase("US", "application/xhtml+xml", "", null)]
        public void InterceptedSuccess_UsesOneAlternateAndCoolsOnlyEvents(
            string region, string type, string body, string mitigation)
        {
            var spec = Request();
            var selector = Selector(region);
            var first = selector.Select(spec.Service, spec.Operation, spec.ReplayPolicy);
            var response = Response(200, type, body, mitigation);
            Assert.AreEqual(PlayerRouteOutcomeKind.Succeeded, UnityPlayerRouteHttpExecutor.ClassifyDefault(response).Kind);
            var outcome = spec.OutcomeClassifier(response);
            Assert.AreEqual(PlayerRouteOutcomeKind.EdgeFault, outcome.Kind);
            Assert.IsFalse(outcome.ConfirmedUnsent);
            Assert.AreEqual(PlayerRouteReplayPolicy.WriteWithSharedIdempotency, spec.ReplayPolicy);
            Assert.IsTrue(selector.TryFailover(first, outcome, TimeSpan.FromSeconds(4), out var second));
            Assert.AreNotEqual(first.Lane, second.Lane);
            Assert.IsFalse(selector.TryFailover(second, outcome, TimeSpan.FromSeconds(3), out _));
            Assert.AreEqual(second.Lane, selector.Select(spec.Service, spec.Operation, spec.ReplayPolicy).Lane);
            Assert.AreEqual(first.Lane, selector.Select("upload_control", "receipt", spec.ReplayPolicy).Lane);
        }

        [TestCase(200)]
        [TestCase(401)]
        [TestCase(403)]
        [TestCase(409)]
        [TestCase(413)]
        [TestCase(429)]
        [TestCase(502)]
        [TestCase(503)]
        public void JsonResponses_KeepNormalPolicyAndDoNotReplay(int status)
        {
            var spec = Request();
            var selector = Selector();
            var first = selector.Select(spec.Service, spec.Operation, spec.ReplayPolicy);
            var response = Response(status);
            var outcome = spec.OutcomeClassifier(response);
            Assert.AreEqual(UnityPlayerRouteHttpExecutor.ClassifyDefault(response).Kind, outcome.Kind);
            Assert.IsFalse(selector.TryFailover(first, outcome, TimeSpan.FromSeconds(5), out _));
        }

        [TestCase(200)]
        [TestCase(522)]
        public void RetryAfter_TakesPriorityOverImmediateFailover(int status)
        {
            var spec = Request();
            CollectionAssert.Contains(spec.CaptureResponseHeaders, "Retry-After");
            var selector = Selector();
            var first = selector.Select(spec.Service, spec.Operation, spec.ReplayPolicy);
            var outcome = spec.OutcomeClassifier(Response(status, "text/html", "<html>", retryAfter: "60"));
            Assert.AreEqual(status, outcome.HttpStatusCode);
            Assert.AreNotEqual(PlayerRouteOutcomeKind.Succeeded, outcome.Kind);
            Assert.IsFalse(selector.TryFailover(first, outcome, TimeSpan.FromSeconds(5), out _));
        }

        [Test]
        public void InterceptedSuccess_RespectsRemainingBudget()
        {
            var spec = Request();
            var selector = Selector();
            var first = selector.Select(spec.Service, spec.Operation, spec.ReplayPolicy);
            var outcome = spec.OutcomeClassifier(Response(200, "application/json", "<html>blocked</html>"));
            Assert.IsFalse(selector.TryFailover(first, outcome, TimeSpan.FromMilliseconds(10), out _));
        }

        [UnityTest]
        public IEnumerator RealRequests_CaptureRetryAfterAlongsideDefaultHeaders()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var endpoint = (IPEndPoint)listener.LocalEndpoint;
                foreach (int status in new[] { 200, 429, 522 })
                {
                    var server = Task.Run(() => ReplyOnLoopback(listener, status));
                    var spec = RoutedUnityBatchHttpClient.CreateRequestSpec(new BatchHttpRequest(
                        $"http://127.0.0.1:{endpoint.Port}/events/v2/batch", "fixture", Encoding.UTF8.GetBytes("{}"), false, 2));
                    spec.UseHubSelectorWhenOverrideIsNull = false;
                    var pending = UnityPlayerRouteHttpExecutor.ExecuteAsync(spec);
                    while (!pending.IsCompleted)
                        yield return null;

                    var response = pending.GetAwaiter().GetResult();
                    Assert.AreEqual(status, response.HttpStatusCode, response.Error);
                    Assert.AreEqual("30", response.GetHeader("Retry-After"));
                    Assert.AreEqual("text/html", response.GetHeader("Content-Type"));
                    Assert.AreEqual("challenge", response.GetHeader("cf-mitigated"));
                    Assert.AreNotEqual(PlayerRouteOutcomeKind.Succeeded, response.Outcome.Kind);
                    StringAssert.StartsWith("POST /events/v2/batch HTTP/", server.GetAwaiter().GetResult());
                }
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string ReplyOnLoopback(TcpListener listener, int status)
        {
            using var client = listener.AcceptTcpClient();
            using var stream = client.GetStream();
            stream.ReadTimeout = 5000;
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            string requestLine = reader.ReadLine();
            while (!string.IsNullOrEmpty(reader.ReadLine())) { }
            if (reader.Read() != '{' || reader.Read() != '}')
                throw new IOException("Incomplete fixture body.");

            byte[] reply = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status} Test\r\nContent-Type: text/html\r\ncf-mitigated: challenge\r\n" +
                "Retry-After: 30\r\nContent-Length: 6\r\nConnection: close\r\n\r\n<html>");
            stream.Write(reply, 0, reply.Length);
            return requestLine;
        }
    }
}
