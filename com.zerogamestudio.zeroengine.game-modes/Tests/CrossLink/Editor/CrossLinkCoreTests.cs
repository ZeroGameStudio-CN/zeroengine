using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ZeroEngine.CrossLink;

#nullable enable

namespace ZeroEngine.Tests.CrossLink
{
    [TestFixture]
    public sealed class CrossLinkCoreTests
    {
        private sealed class StaticGrantVerifier : ICrossLinkGrantVerifier
        {
            private readonly string _expectedSig;
            public StaticGrantVerifier(string expectedSig) => _expectedSig = expectedSig;
            public bool Verify(string keyId, byte[] canonicalPayloadUtf8, string signature) =>
                keyId == "gk1" && signature == _expectedSig && canonicalPayloadUtf8.Length > 0;
        }

        [Test]
        public void SnapshotStore_SupportsNestedJsonAndStaleDetection()
        {
            var root = Path.Combine(Path.GetTempPath(), "ze_cl_snap_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CrossLinkSnapshotStore(root);
                var data = new JObject
                {
                    ["character"] = new JObject { ["active_id"] = "yue", ["tier"] = 3 },
                    ["scores"] = new JArray(100, 250)
                };
                Assert.That(store.TryWriteSnapshot("game_a", "1.2.0", 1700000100L, 4, data, out var err), Is.True, err);
                Assert.That(store.TryReadSnapshot("game_a", out var snap), Is.True);
                Assert.That(snap, Is.Not.Null);
                Assert.That(snap!.TryGetNested("character.active_id", out var tok), Is.True);
                Assert.That(tok!.Value<string>(), Is.EqualTo("yue"));
                Assert.That(snap.IsStaleAt(1700000150L, 60), Is.False);
                Assert.That(snap.IsStaleAt(1700000200L, 60), Is.True);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Test]
        public void GrantMailbox_EnforcesSignatureOwnershipAndIdempotentClaimLedger()
        {
            var root = Path.Combine(Path.GetTempPath(), "ze_cl_grant_" + Guid.NewGuid().ToString("N"));
            try
            {
                var writer = new CrossLinkGrantMailbox(root);
                var unsignedGrant = new CrossLinkGrant("g_unsigned", "pet_a", "game_b", "cosmetic.hat", 1700000200L);
                var signedGrant = new CrossLinkGrant("g_signed", "pet_a", "game_b", "cosmetic.wings", 1700000201L,
                    new Dictionary<string, string> { ["tier"] = "gold" }, "gk1", "valid_sig");
                var tamperedGrant = new CrossLinkGrant("g_bad", "pet_a", "game_b", "cosmetic.fake", 1700000202L,
                    null, "gk1", "bad_sig");

                Assert.That(writer.TryWriteGrant(unsignedGrant, out _), Is.True);
                Assert.That(writer.TryWriteGrant(signedGrant, out _), Is.True);
                Assert.That(writer.TryWriteGrant(tamperedGrant, out _), Is.True);

                var ownedSources = new HashSet<string>(StringComparer.Ordinal) { "pet_a" };
                var strictReader = new CrossLinkGrantMailbox(
                    root, new StaticGrantVerifier("valid_sig"), requireSignature: true,
                    sourceGame => ownedSources.Contains(sourceGame));

                var pending = strictReader.ReadPendingGrants("game_b");
                Assert.That(pending.Count, Is.EqualTo(1));
                Assert.That(pending[0].GrantId, Is.EqualTo("g_signed"));

                // Claim once -> ledger prevents duplicate claim on future reads.
                Assert.That(strictReader.TryMarkClaimed("game_b", pending[0].ReceiptKey, out var cerr), Is.True, cerr);
                Assert.That(strictReader.ReadPendingGrants("game_b").Count, Is.EqualTo(0));

                // Source app not owned -> blocked even if signed.
                ownedSources.Clear();
                Assert.That(strictReader.ReadPendingGrants("game_b", new HashSet<string>()).Count, Is.EqualTo(0));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Test]
        public void LocalTcpIpc_SupportsNestedPayloadPrefixFilterAndPingPong()
        {
            var root = Path.Combine(Path.GetTempPath(), "ze_cl_ipc_" + Guid.NewGuid().ToString("N"));
            try
            {
                using var host = new CrossLinkLocalTcpHost("game_a", root);
                Assert.That(host.TryStart(out var err), Is.True, err);

                using var client = new CrossLinkLocalTcpClient("game_a", root, new[] { "boss.*" });
                var received = new List<CrossLinkEvent>();
                client.EventReceived += ev => received.Add(ev);
                Assert.That(client.TryConnect(), Is.True);

                for (var i = 0; i < 40 && !client.IsConnected; i++) { host.Poll(); client.Poll(false); Thread.Sleep(10); }
                Assert.That(client.IsConnected, Is.True);
                Assert.That(client.SendPing(), Is.True);

                host.BroadcastEvent(CrossLinkEventTypes.SessionVictory, new[] { "run" }, new JObject { ["kills"] = 99 });
                host.BroadcastEvent(CrossLinkEventTypes.BossDefeated, new[] { "combat" },
                    new JObject { ["boss"] = new JObject { ["id"] = "ying", ["kills"] = 120 } });

                for (var i = 0; i < 40 && received.Count < 1; i++) { host.Poll(); client.Poll(false); Thread.Sleep(10); }
                Assert.That(received.Count, Is.EqualTo(1));
                Assert.That(received[0].EventType, Is.EqualTo(CrossLinkEventTypes.BossDefeated));
                Assert.That(received[0].TryGetString("boss.id", out var bid) && bid == "ying", Is.True);
                Assert.That(received[0].TryGetDouble("boss.kills", out var kills) && kills == 120, Is.True);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Test]
        public void Router_SupportsWildcardsNumericPredicatesAndCooldown()
        {
            long nowMs = 10_000L;
            var router = new CrossLinkEventRouter(new[]
            {
                new CrossLinkReactionRule
                {
                    RuleId = "r.boss.high_kills",
                    SourceGameFilter = "game_*",
                    EventTypeFilter = "boss.*",
                    PayloadMatchKey = "kills",
                    HasPayloadMin = true,
                    PayloadMinValue = 100,
                    CooldownSeconds = 5f,
                    Priority = 10,
                    ActionId = "pet.super_cheer"
                },
                new CrossLinkReactionRule
                {
                    RuleId = "r.boss.fallback",
                    EventTypeFilter = "boss.*",
                    Priority = 1,
                    ActionId = "pet.normal_cheer"
                }
            }, () => nowMs);

            var lowEv = new CrossLinkEvent("game_a", 1, nowMs, CrossLinkEventTypes.BossDefeated, null, new JObject { ["kills"] = 20 });
            Assert.That(router.Route(lowEv)[0].ActionId, Is.EqualTo("pet.normal_cheer"));

            var highEv = new CrossLinkEvent("game_a", 2, nowMs, CrossLinkEventTypes.BossDefeated, null, new JObject { ["kills"] = 150 });
            Assert.That(router.Route(highEv)[0].ActionId, Is.EqualTo("pet.super_cheer"));

            // Within 5s cooldown -> high_kills skipped, fallback fires.
            nowMs += 2000L;
            Assert.That(router.Route(highEv)[0].ActionId, Is.EqualTo("pet.normal_cheer"));

            // After cooldown -> high_kills fires again.
            nowMs += 4000L;
            Assert.That(router.Route(highEv)[0].ActionId, Is.EqualTo("pet.super_cheer"));
        }
    }
}
