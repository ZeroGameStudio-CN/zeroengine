using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ZeroEngine.Leaderboards.Catalog;

namespace ZeroEngine.Leaderboards.Tests.Catalog
{
    public sealed class LeaderboardCatalogCoreTests
    {
        private string tempDir;

        [SetUp]
        public void SetUp()
        {
            tempDir = Path.Combine(Path.GetTempPath(), "ze-catalog-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
                try { Directory.Delete(tempDir, true); } catch (IOException) { }
        }

        private static LeaderboardCatalogIsolationPolicy MakeSharedPolicy() =>
            LeaderboardCatalogIsolationPolicy.SharedBackend(
                allowedModes: new[] { "speedrun", "endless", "stages" },
                productionActiveReadPrefix: "GAME_Trusted_v1_",
                testActiveReadPrefix: "GAME_TrustedCanary_test_v1_",
                testSubmitPrefix: "GAME_TestIn_v1_",
                productionForbiddenReadPrefixes: new[] { "GAME_TrustedCanary" },
                productionForbiddenSubmitBoards: new[] { "GAME_CanaryInput_v1" });

        private static LeaderboardCatalogIsolationPolicy MakeDedicatedPolicy() =>
            LeaderboardCatalogIsolationPolicy.DedicatedDeployment(
                deploymentId: "stage-game",
                allowedModes: new[] { "stages" },
                bindings: new[]
                {
                    new CatalogChannelDeploymentBinding("production", "https://prod.example.invalid/lb", "stage-prod-db"),
                    new CatalogChannelDeploymentBinding("test", "https://test.example.invalid/lb", "stage-test-db")
                });

        private static LeaderboardCatalogSnapshot MakeValidProdSnapshot() => new(
            schemaVersion: 1,
            channel: "production",
            revision: "rev_prod_0001",
            acceptNewRuns: true,
            collectEvidence: false,
            ttlSeconds: 300,
            noticeKey: string.Empty,
            entries: new[]
            {
                new LeaderboardCatalogEntry(
                    slot: "endless:current",
                    mode: "endless",
                    season: 2,
                    logicalBoard: "S2_Endless",
                    submitBoard: "S2_Endless",
                    readBoard: "GAME_Trusted_v1_S2_Endless",
                    descending: true,
                    writable: true,
                    readonlyArchive: false),
                new LeaderboardCatalogEntry(
                    slot: "archive:s1:endless",
                    mode: "endless",
                    season: 1,
                    logicalBoard: "S1_Endless",
                    submitBoard: string.Empty,
                    readBoard: "S1_Endless",
                    descending: true,
                    writable: false,
                    readonlyArchive: true)
            });

        [TestCase("", "production")]
        [TestCase("public", "production")]
        [TestCase(null, "test")]
        [TestCase("pobtest", "test")]
        [TestCase("PUBLIC", "test")]
        [TestCase("beta", "test")]
        public void ResolveFromSteamBranch_MapsOnlyEmptyAndExactPublicToProduction(string branch, string expected)
        {
            Assert.That(LeaderboardCatalogChannel.ResolveFromSteamBranch(branch), Is.EqualTo(expected));
        }

        [Test]
        public void IsolationPolicy_AllowsCanaryDenyCoveringTestPrefixAndRejectsBrokenConfigs()
        {
            var shared = MakeSharedPolicy();
            Assert.That(shared.IsValidActiveReadBoardForChannel("GAME_Trusted_v1_S2", "production"), Is.True);
            Assert.That(shared.IsValidActiveReadBoardForChannel("GAME_Trusted_v1_", "production"), Is.False); // non-empty suffix
            Assert.That(shared.IsValidActiveReadBoardForChannel("GAME_TrustedCanary_test_v1_S2", "test"), Is.True);
            Assert.That(shared.IsValidActiveReadBoardForChannel("GAME_TrustedCanary_test_v1_", "test"), Is.False);
            Assert.That(shared.IsValidArchiveReadBoardForChannel("GAME_TrustedCanary_S1", "production"), Is.False);
            Assert.That(shared.IsValidArchiveReadBoardForChannel("GAME_Trusted_v1_S1", "test"), Is.False);
            Assert.That(shared.IsValidSubmitBoardForChannel("GAME_CanaryInput_v1", "production"), Is.False);
            Assert.That(shared.IsValidSubmitBoardForChannel("GAME_TestIn_v1_S2", "test"), Is.True);
            Assert.That(shared.IsValidSubmitBoardForChannel("GAME_TestIn_v1_", "test"), Is.False);

            // Overlapping active prefixes rejected.
            Assert.Throws<ArgumentException>(() => LeaderboardCatalogIsolationPolicy.SharedBackend(
                new[] { "endless" }, "GAME_Trusted_", "GAME_Trusted_Test_", "GAME_TestIn_"));
            // Forbidden read prefix shadowing production active read prefix rejected.
            Assert.Throws<ArgumentException>(() => LeaderboardCatalogIsolationPolicy.SharedBackend(
                new[] { "endless" }, "GAME_Trusted_v1_", "GAME_Canary_v1_", "GAME_TestIn_",
                productionForbiddenReadPrefixes: new[] { "GAME_Trusted_" }));
        }

        [Test]
        public void DedicatedDeployment_AllowsIdenticalBoardNamesOnlyWithIsolatedBindings()
        {
            Assert.Throws<ArgumentException>(() => LeaderboardCatalogIsolationPolicy.DedicatedDeployment(
                "stage", new[] { "stages" }, new[]
                {
                    new CatalogChannelDeploymentBinding("production", "https://prod.example.invalid/lb", "same-ns"),
                    new CatalogChannelDeploymentBinding("test", "https://test.example.invalid/lb", "same-ns")
                }));
            Assert.Throws<ArgumentException>(() => LeaderboardCatalogIsolationPolicy.DedicatedDeployment(
                "stage", new[] { "stages" }, new[]
                {
                    new CatalogChannelDeploymentBinding("production", "https://same.example.invalid/lb", "ns-prod"),
                    new CatalogChannelDeploymentBinding("test", "https://same.example.invalid/lb", "ns-test")
                }));

            var dedicated = MakeDedicatedPolicy();
            Assert.That(dedicated.MatchesEndpoint("https://prod.example.invalid/lb", "production"), Is.True);
            Assert.That(dedicated.MatchesEndpoint("https://test.example.invalid/lb", "production"), Is.False);

            var snap = new LeaderboardCatalogSnapshot(1, "production", "rev_ded_1", true, false, 300, "",
                new[] { new LeaderboardCatalogEntry("stages:current", "stages", 1, "SeasonOne", "SeasonOne", "ranked.s1", true, true, false) });
            Assert.That(LeaderboardCatalogValidator.TryValidate(snap, "production", dedicated, out var reason), Is.True, reason);
            Assert.That(LeaderboardCatalogValidator.IsValidFrozenRoute(
                "https://prod.example.invalid/lb", "https://prod.example.invalid/lb", "production",
                "SeasonOne", "ranked.s1", "rev_ded_1", dedicated), Is.True);
            Assert.That(LeaderboardCatalogValidator.IsValidFrozenRoute(
                "https://test.example.invalid/lb", "https://test.example.invalid/lb", "production",
                "SeasonOne", "ranked.s1", "rev_ded_1", dedicated), Is.False);
        }

        [Test]
        public void StrictJson_RejectsMalformedDuplicateKeysOverflowAndAllowsBoundedMeta()
        {
            var policy = MakeSharedPolicy();
            string validJson = "{\"schemaVersion\":1,\"channel\":\"production\",\"revision\":\"r1\",\"acceptNewRuns\":true," +
                "\"collectEvidence\":false,\"ttlSeconds\":300,\"noticeKey\":\"\",\"meta\":{\"badge\":\"S2\",\"flag\":true,\"n\":3,\"ignoredFuture\":{\"nested\":1}}," +
                "\"entries\":[{\"slot\":\"endless:current\",\"mode\":\"endless\",\"season\":2,\"logicalBoard\":\"S2_Endless\"," +
                "\"submitBoard\":\"S2_Endless\",\"readBoard\":\"GAME_Trusted_v1_S2_Endless\",\"descending\":true," +
                "\"writable\":true,\"readonlyArchive\":false,\"meta\":{\"tag\":\"hot\"}}]}";
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(validJson, "production", policy, out var parsed, out var reason), Is.True, reason);
            Assert.That(parsed.Meta["badge"], Is.EqualTo("S2"));
            Assert.That(parsed.Meta.ContainsKey("ignoredFuture"), Is.False);
            Assert.That(parsed.Entries[0].Meta["tag"], Is.EqualTo("hot"));

            // Duplicate key (including post-unescape duplicate) rejected.
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                validJson.Replace("\"noticeKey\":\"\"", "\"noticeKey\":\"\",\"notice\\u004bey\":\"\""),
                "production", policy, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("duplicate_json_key"));

            // Missing required field rejected (JsonUtility would silently default false!).
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                validJson.Replace("\"writable\":true,", ""),
                "production", policy, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("missing_field_writable"));

            // Bool/int confusion & float-as-int rejected.
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                validJson.Replace("\"ttlSeconds\":300", "\"ttlSeconds\":300.0"),
                "production", policy, out _, out reason), Is.False);
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                validJson.Replace("\"acceptNewRuns\":true", "\"acceptNewRuns\":1"),
                "production", policy, out _, out reason), Is.False);

            // Unknown control field outside meta rejected.
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                validJson.Replace("\"noticeKey\":\"\"", "\"noticeKey\":\"\",\"extraControl\":true"),
                "production", policy, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("unknown_field"));

            // Trailing content rejected.
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                validJson + " {}", "production", policy, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("trailing_json"));

            // Invalid UTF-8 rejected.
            Assert.That(LeaderboardCatalogValidator.TryParseAndValidate(
                new byte[] { 0x7b, 0xff, 0x7d }, "production", policy, out _, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("invalid_utf8"));
        }

        [Test]
        public void Validator_RejectsAmbiguousLogicalBoardAndInvalidETags()
        {
            var policy = MakeSharedPolicy();
            var ambiguous = new LeaderboardCatalogSnapshot(1, "production", "r1", true, false, 300, "", new[]
            {
                new LeaderboardCatalogEntry("slot_a", "endless", 2, "S2_Endless", "S2_Endless", "GAME_Trusted_v1_S2_A", true, true, false),
                new LeaderboardCatalogEntry("slot_b", "endless", 2, "S2_Endless", "S2_Endless_B", "GAME_Trusted_v1_S2_B", true, true, false)
            });
            Assert.That(LeaderboardCatalogValidator.TryValidate(ambiguous, "production", policy, out var reason), Is.False);
            Assert.That(reason, Is.EqualTo("ambiguous_logical_board"));

            Assert.That(LeaderboardCatalogValidator.IsValidSingleEntityTag("\"abc123\""), Is.True);
            Assert.That(LeaderboardCatalogValidator.IsValidSingleEntityTag("W/\"abc123\""), Is.True);
            Assert.That(LeaderboardCatalogValidator.IsValidSingleEntityTag("*"), Is.False);
            Assert.That(LeaderboardCatalogValidator.IsValidSingleEntityTag("\"a\", \"b\""), Is.False);
            Assert.That(LeaderboardCatalogValidator.IsValidSingleEntityTag("unquoted"), Is.False);
        }

        [Test]
        public async Task Cache_EnforcesFreshWriteClockSkew304RetryCoalescingAndCallerOnlyCancellation()
        {
            long now = 1_700_000_000;
            var policy = MakeSharedPolicy();
            var store = new LeaderboardCatalogFileStore(tempDir, policy);
            var transport = new FakeTransport();
            var snap = MakeValidProdSnapshot();

            // Empty cache receives 304 -> unconditionally retries once with etag=null.
            transport.Enqueue(LeaderboardCatalogFetchResult.NotModified("\"v1\"", 304));
            transport.Enqueue(LeaderboardCatalogFetchResult.UpdatedRawJson(LeaderboardCatalogJson.SerializeSnapshot(snap), "\"v1\"", 200));

            var cache = new LeaderboardCatalogCache("https://api.example.invalid/lb", "production", policy, transport, store, () => now);
            var first = await cache.RefreshAsync(force: true);
            Assert.That(first.Status, Is.EqualTo(LeaderboardCatalogRefreshStatus.Updated));
            Assert.That(transport.SentETags, Is.EqualTo(new string[] { null, null }));

            // Fresh write resolution succeeds; unmanaged slot yields NoDecision; archive yields Denied(board_unavailable).
            var writeRes = cache.ResolveWritableSlot("endless:current");
            Assert.That(writeRes.Status, Is.EqualTo(CatalogRouteStatus.Resolved));
            Assert.That(writeRes.Route.ReadBoardRef.Key, Is.EqualTo("GAME_Trusted_v1_S2_Endless"));
            Assert.That(writeRes.Route.ReadBoardRef.Order, Is.EqualTo(LeaderboardOrder.HigherIsBetter));
            Assert.That(cache.ResolveWritableSlot("weekly:current").Status, Is.EqualTo(CatalogRouteStatus.NoDecision));
            var archWrite = cache.ResolveWritableSlot("archive:s1:endless");
            Assert.That(archWrite.Status, Is.EqualTo(CatalogRouteStatus.Denied));
            Assert.That(archWrite.DenialReason, Is.EqualTo("board_unavailable"));

            // Future fetchedAtUnix (clock skew backwards) must be treated as stale for writes!
            Assert.That(cache.IsStale(now - 10), Is.True);
            now -= 10;
            Assert.That(cache.ResolveWritableSlot("endless:current").Status, Is.EqualTo(CatalogRouteStatus.NoDecision));
            // Read routing still works offline / stale.
            Assert.That(cache.ResolveReadSlot("endless:current").Status, Is.EqualTo(CatalogRouteStatus.Resolved));

            // Advance past TTL -> 304 with matching ETag renews freshness.
            now = 1_700_000_400;
            transport.Enqueue(LeaderboardCatalogFetchResult.NotModified("\"v1\"", 304));
            var renewed = await cache.RefreshAsync();
            Assert.That(renewed.Status, Is.EqualTo(LeaderboardCatalogRefreshStatus.RefreshedNotModified));
            Assert.That(transport.SentETags[2], Is.EqualTo("\"v1\""));
            Assert.That(cache.ResolveWritableSlot("endless:current").Status, Is.EqualTo(CatalogRouteStatus.Resolved));

            // Disk persistence survives reload into a new cache instance.
            var reloaded = new LeaderboardCatalogCache("https://api.example.invalid/lb/", "production", policy, transport, store, () => now);
            Assert.That(reloaded.LoadFromStore(), Is.True);
            Assert.That(reloaded.Current.Revision, Is.EqualTo(snap.Revision));
            Assert.That(reloaded.CurrentETag, Is.EqualTo("\"v1\""));

            // Single-flight coalescing: cancelling one caller does NOT cancel the shared fetch for others.
            var gate = new TaskCompletionSource<LeaderboardCatalogFetchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transport.NextGate = gate.Task;
            using var callerCts = new CancellationTokenSource();
            var t1 = cache.RefreshAsync(force: true, callerCts.Token);
            var t2 = cache.RefreshAsync(force: true);
            callerCts.Cancel();
            Assert.CatchAsync<OperationCanceledException>(async () => await t1);
            gate.SetResult(LeaderboardCatalogFetchResult.NotModified("\"v1\"", 304));
            var r2 = await t2;
            Assert.That(r2.Status, Is.EqualTo(LeaderboardCatalogRefreshStatus.RefreshedNotModified));
        }

        private sealed class FakeTransport : ILeaderboardCatalogTransport
        {
            private readonly Queue<LeaderboardCatalogFetchResult> queue = new();
            public List<string> SentETags { get; } = new();
            public Task<LeaderboardCatalogFetchResult> NextGate { get; set; }

            public void Enqueue(LeaderboardCatalogFetchResult result) => queue.Enqueue(result);

            public async Task<LeaderboardCatalogFetchResult> FetchCatalogAsync(string channel, string etag, CancellationToken cancellationToken = default)
            {
                SentETags.Add(etag);
                if (NextGate != null)
                {
                    var g = NextGate;
                    NextGate = null;
                    return await g.ConfigureAwait(false);
                }
                return queue.Count > 0 ? queue.Dequeue() : LeaderboardCatalogFetchResult.Failed("empty");
            }
        }
    }
}
