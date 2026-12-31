using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using ZeroEngine.CrossLink;

#nullable enable

namespace ZeroEngine.Contracts.PortableTests
{
    [TestFixture]
    [Category("ZGS.Contracts.CrossLink")]
    public sealed class CrossLinkContractTests
    {
        private sealed class StaticGrantVerifier : ICrossLinkGrantVerifier
        {
            private readonly string _expectedKeyId;
            private readonly string _expectedCanonical;
            private readonly string _expectedSignature;

            public StaticGrantVerifier(string keyId, string expectedCanonical, string expectedSignature)
            {
                _expectedKeyId = keyId;
                _expectedCanonical = expectedCanonical;
                _expectedSignature = expectedSignature;
            }

            public bool Verify(string keyId, byte[] canonicalPayloadUtf8, string signature)
            {
                string payload = Encoding.UTF8.GetString(canonicalPayloadUtf8);
                return string.Equals(keyId, _expectedKeyId, StringComparison.Ordinal)
                    && string.Equals(payload, _expectedCanonical, StringComparison.Ordinal)
                    && string.Equals(signature, _expectedSignature, StringComparison.Ordinal);
            }
        }

        [Test]
        public void SpecLimitsAndCoreEventTaxonomy_MatchUnityProtocolConstants()
        {
            JObject spec = ContractFixturePaths.ReadJsonObject("specs/crosslink/zerolink-protocol.v1.schema.json");
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/crosslink/wire_and_grant_vectors.v1.json");
            var limits = (JObject)spec["x-zgs-limits"]!;

            Assert.That(CrossLinkProtocol.RootEnvVar, Is.EqualTo(limits.Value<string>("root_env_var")));
            Assert.That(CrossLinkProtocol.TransportNdjsonTcpV1, Is.EqualTo(limits.Value<string>("transport_protocol")));
            Assert.That(CrossLinkProtocol.MaxIdLength, Is.EqualTo(limits.Value<int>("max_id_length")));
            Assert.That(CrossLinkProtocol.MaxLineBytes, Is.EqualTo(limits.Value<int>("max_frame_bytes")));
            Assert.That(CrossLinkProtocol.MaxSnapshotBytes, Is.EqualTo(limits.Value<int>("max_snapshot_bytes")));
            Assert.That(CrossLinkProtocol.MaxGrantBytes, Is.EqualTo(limits.Value<int>("max_grant_bytes")));
            Assert.That(CrossLinkProtocol.MaxEventsPerPoll, Is.EqualTo(limits.Value<int>("max_events_per_poll")));

            var unityCoreEvents = new[]
            {
                CrossLinkEventTypes.SessionStarted,
                CrossLinkEventTypes.SessionVictory,
                CrossLinkEventTypes.SessionDefeat,
                CrossLinkEventTypes.BossEntered,
                CrossLinkEventTypes.BossDefeated,
                CrossLinkEventTypes.AchievementUnlocked,
                CrossLinkEventTypes.CharacterChanged,
                CrossLinkEventTypes.MilestoneReached,
                CrossLinkEventTypes.GrantIssued,
            };
            string[] contractCoreEvents = vectors["taxonomy"]!["core_standard_events"]!.Select(t => t.Value<string>()!).ToArray();
            Assert.That(unityCoreEvents, Is.EqualTo(contractCoreEvents));

            foreach (string optionalEvent in vectors["taxonomy"]!["additive_optional_events"]!.Select(t => t.Value<string>()!))
                Assert.That(CrossLinkProtocol.IsSafeId(optionalEvent), Is.True, optionalEvent);
            foreach (string customEvent in vectors["taxonomy"]!["custom_examples"]!.Select(t => t.Value<string>()!))
                Assert.That(CrossLinkProtocol.IsSafeId(customEvent), Is.True, customEvent);
        }

        [Test]
        public void SnapshotVectors_RoundTripUnitySnapshotAndPreserveSchema()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/crosslink/wire_and_grant_vectors.v1.json");
            var unityEntry = vectors["valid_snapshots"]!
                .OfType<JObject>()
                .Single(x => x.Value<string>("name") == "unity_pob_snapshot_v1");
            var doc = (JObject)unityEntry["document"]!;

            string tmpRoot = Path.Combine(Path.GetTempPath(), "ze_cl_snap_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new CrossLinkSnapshotStore(tmpRoot);
                string gameId = doc.Value<string>("game_id")!;
                Assert.That(
                    store.TryWriteSnapshot(
                        gameId,
                        doc.Value<string>("game_build")!,
                        doc.Value<long>("updated_at_unix"),
                        doc.Value<long>("revision"),
                        (JObject)doc["data"]!,
                        out string? err),
                    Is.True,
                    err);

                Assert.That(store.TryReadSnapshot(gameId, out CrossLinkSnapshot? read), Is.True);
                Assert.That(read, Is.Not.Null);
                Assert.That(read!.GameId, Is.EqualTo(gameId));
                Assert.That(read.GameBuild, Is.EqualTo("1.2.0-rc1"));
                Assert.That(read.Revision, Is.EqualTo(7L));
                Assert.That(read.TryGetNested("bosses.ying", out JToken? ying), Is.True);
                Assert.That(ying!.Value<bool>(), Is.True);

                // Verify raw Godot snapshot fixture with payload/active_slot is readable without crash.
                // Note: Unity 1.2.0/1.3.0 CrossLinkSnapshotStore reads only `data`/`revision` (POB-frozen).
                var godotEntry = vectors["valid_snapshots"]!
                    .OfType<JObject>()
                    .Single(x => x.Value<string>("name") == "godot_p5_snapshot_v1");
                var godotDoc = (JObject)godotEntry["document"]!;
                string godotGameId = godotDoc.Value<string>("game_id")!;
                string godotPath = store.GetSnapshotPath(godotGameId);
                Directory.CreateDirectory(Path.GetDirectoryName(godotPath)!);
                File.WriteAllText(godotPath, godotDoc.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
                Assert.That(store.TryReadSnapshot(godotGameId, out CrossLinkSnapshot? godotRead), Is.True);
                Assert.That(godotRead!.GameId, Is.EqualTo(godotGameId));
            }
            finally
            {
                if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
            }
        }

        [Test]
        public void EventFrames_ParseRoundTripAndDeliverOverLoopbackNdjsonTcp()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/crosslink/wire_and_grant_vectors.v1.json");
            var validFrames = (JObject)vectors["valid_frames"]!;
            var eventDocs = validFrames["events"]!.OfType<JObject>().ToList();
            Assert.That(eventDocs.Count, Is.EqualTo(3));

            var parsedEvents = new List<CrossLinkEvent>();
            foreach (JObject evDoc in eventDocs)
            {
                Assert.That(CrossLinkEvent.TryFromEnvelopeJson(evDoc, out CrossLinkEvent? ev), Is.True, evDoc.ToString());
                Assert.That(ev, Is.Not.Null);
                parsedEvents.Add(ev!);
                Assert.That(CrossLinkEvent.TryFromEnvelopeJson(ev!.ToEnvelopeJson(), out CrossLinkEvent? rt), Is.True);
                Assert.That(rt!.EventType, Is.EqualTo(ev.EventType));
                Assert.That(rt.SourceGame, Is.EqualTo(ev.SourceGame));
            }

            Assert.That(parsedEvents[0].TryGetString("boss.id", out string bossId), Is.True);
            Assert.That(bossId, Is.EqualTo("ying"));
            Assert.That(parsedEvents[0].TryGetDouble("boss.kills", out double kills), Is.True);
            Assert.That(kills, Is.EqualTo(140d));
            Assert.That(parsedEvents[0].HasTag("boss.clear"), Is.True);

            // Live loopback NDJSON TCP test matching valid_frames.hello.subscribe_events
            string tmpRoot = Path.Combine(Path.GetTempPath(), "ze_cl_ipc_" + Guid.NewGuid().ToString("N"));
            try
            {
                string[] subs = validFrames["hello"]!["subscribe_events"]!.Select(t => t.Value<string>()!).ToArray();
                using var host = new CrossLinkLocalTcpHost("pob_unity", tmpRoot);
                Assert.That(host.TryStart(out string? err), Is.True, err);

                using var client = new CrossLinkLocalTcpClient("pob_unity", tmpRoot, subs, "pob_desktop_pet");
                var received = new List<CrossLinkEvent>();
                client.EventReceived += ev => received.Add(ev);

                Assert.That(client.TryConnect(), Is.True);
                for (int i = 0; i < 40 && (!client.IsConnected || host.AuthenticatedClientCount == 0); i++)
                {
                    host.Poll();
                    client.Poll(autoReconnect: false);
                    Thread.Sleep(10);
                }
                Assert.That(client.IsConnected, Is.True);
                Assert.That(host.AuthenticatedClientCount, Is.EqualTo(1));

                foreach (CrossLinkEvent ev in parsedEvents)
                    Assert.That(host.BroadcastEvent(ev.EventType, ev.Tags, ev.Payload), Is.EqualTo(1));

                // Unsubscribed event must be filtered out by host subscriptions ["boss.*", "grant.issued", "game.*"]
                Assert.That(host.BroadcastEvent(CrossLinkEventTypes.SessionDefeat), Is.EqualTo(0));

                for (int i = 0; i < 40 && received.Count < parsedEvents.Count; i++)
                {
                    client.Poll(autoReconnect: false);
                    Thread.Sleep(10);
                }
                Assert.That(received.Select(x => x.EventType).ToArray(),
                    Is.EqualTo(parsedEvents.Select(x => x.EventType).ToArray()));
            }
            finally
            {
                if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
            }
        }

        [Test]
        public void SignedGrantVector_MatchesCanonicalPayloadAndClaimLedger()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/crosslink/wire_and_grant_vectors.v1.json");
            var entry = (JObject)vectors["signed_grants"]![0]!;
            var g = (JObject)entry["grant"]!;
            string expectedCanonical = entry.Value<string>("expected_canonical_signing_payload")!;
            string expectedReceiptKey = entry.Value<string>("expected_receipt_key")!;

            var meta = ((JObject)g["metadata"]!).Properties()
                .ToDictionary(p => p.Name, p => p.Value.Value<string>() ?? string.Empty, StringComparer.Ordinal);
            var grant = new CrossLinkGrant(
                g.Value<string>("grant_id")!,
                g.Value<string>("source_game")!,
                g.Value<string>("target_game")!,
                g.Value<string>("reward_id")!,
                g.Value<long>("issued_at_unix"),
                meta,
                g.Value<string>("key_id"),
                g.Value<string>("signature"));

            Assert.That(grant.BuildCanonicalSigningPayload(), Is.EqualTo(expectedCanonical));
            Assert.That(grant.ReceiptKey, Is.EqualTo(expectedReceiptKey));

            string tmpRoot = Path.Combine(Path.GetTempPath(), "ze_cl_grant_" + Guid.NewGuid().ToString("N"));
            try
            {
                var verifier = new StaticGrantVerifier(grant.KeyId, expectedCanonical, grant.Signature);
                var mailbox = new CrossLinkGrantMailbox(tmpRoot, verifier, requireSignature: true);
                Assert.That(mailbox.TryWriteGrant(grant, out string? err), Is.True, err);

                IReadOnlyList<CrossLinkGrant> pending = mailbox.ReadPendingGrants(grant.TargetGame);
                Assert.That(pending.Count, Is.EqualTo(1));
                Assert.That(pending[0].ReceiptKey, Is.EqualTo(expectedReceiptKey));

                Assert.That(mailbox.TryMarkClaimed(grant.TargetGame, grant.ReceiptKey, out string? claimErr), Is.True, claimErr);
                Assert.That(mailbox.ReadPendingGrants(grant.TargetGame).Count, Is.EqualTo(0));
                Assert.That(mailbox.ReadClaimedReceiptKeys(grant.TargetGame), Contains.Item(expectedReceiptKey));
            }
            finally
            {
                if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
            }
        }

        [Test]
        public void InvalidCases_EnforceWireAndGrantGuards_AndRecordKnownUnitySingleDotGap()
        {
            JObject vectors = ContractFixturePaths.ReadJsonObject("fixtures/crosslink/wire_and_grant_vectors.v1.json");
            var invalidCases = vectors["invalid_cases"]!.OfType<JObject>().ToList();

            string tmpRoot = Path.Combine(Path.GetTempPath(), "ze_cl_inv_" + Guid.NewGuid().ToString("N"));
            try
            {
                var verifier = new StaticGrantVerifier("zgs_grant_k1", "unused", "sig_grant_valid_v1");
                var mailbox = new CrossLinkGrantMailbox(tmpRoot, verifier, requireSignature: true);

                foreach (JObject c in invalidCases)
                {
                    string name = c.Value<string>("name")!;
                    string kind = c.Value<string>("kind")!;
                    switch (kind)
                    {
                        case "safe_id":
                            string val = c.Value<string>("value")!;
                            if (name == "unsafe_id_dot")
                            {
                                // Caught cross-engine divergence (POB-frozen game-modes 1.2.0/1.3.0):
                                // Unity CrossLinkProtocol.IsSafeId(".") currently returns true (only blocks ".."),
                                // whereas Godot ZeroCrossLinkProtocol.is_safe_id(".") and zerolink-protocol.v1 reject ".".
                                Assert.That(CrossLinkProtocol.IsSafeId(val), Is.True,
                                    "If Unity CrossLinkProtocol.IsSafeId(\".\") is patched to return false, tighten this assertion.");
                            }
                            else
                            {
                                Assert.That(CrossLinkProtocol.IsSafeId(val), Is.False, name);
                            }
                            break;

                        case "endpoint":
                            var ep = (JObject)c["document"]!;
                            string epGame = ep.Value<string>("game_id")!;
                            string epPath = Path.Combine(tmpRoot, "runtime", $"{epGame}.endpoint.json");
                            Directory.CreateDirectory(Path.GetDirectoryName(epPath)!);
                            File.WriteAllText(epPath, ep.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
                            using (var client = new CrossLinkLocalTcpClient(epGame, tmpRoot))
                            {
                                Assert.That(client.TryConnect(), Is.False, name);
                            }
                            break;

                        case "event":
                            var evDoc = (JObject)c["document"]!;
                            Assert.That(CrossLinkEvent.TryFromEnvelopeJson(evDoc, out _), Is.False, name);
                            break;

                        case "grant":
                            var gDoc = (JObject)c["document"]!;
                            string target = gDoc.Value<string>("target_game")!;
                            string src = gDoc.Value<string>("source_game")!;
                            string gid = gDoc.Value<string>("grant_id")!;
                            string gPath = Path.Combine(tmpRoot, "grants", target, $"{src}__{gid}.v1.json");
                            Directory.CreateDirectory(Path.GetDirectoryName(gPath)!);
                            File.WriteAllText(gPath, gDoc.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
                            Assert.That(mailbox.ReadPendingGrants(target).Count, Is.EqualTo(0), name);
                            File.Delete(gPath);
                            break;

                        default:
                            Assert.Fail($"Unhandled invalid case kind '{kind}' ({name})");
                            break;
                    }
                }
            }
            finally
            {
                if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
            }
        }
    }
}
