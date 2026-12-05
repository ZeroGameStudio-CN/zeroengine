#if UNITY_INCLUDE_TESTS && ZEROENGINE_MULTIPLAYER_FISHNET
using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Multiplayer.FishNet;

namespace ZeroEngine.Multiplayer.Tests.FishNet
{
    public sealed class SessionSupportBundleTests
    {
        private enum RunPhase { Offline, Fighting }

        [Test]
        public void RecentEventsAreBoundedAndOnlyRetainHashedIdentity()
        {
            var ring = new SessionSupportEventRing();
            string hash = SessionSupportBundleWriter.HashIdentifier("private-session");
            for (int i = 0; i <= SessionSupportEventRing.Capacity; i++)
                ring.Record($"event-{i}", "lobby", "ok", hash);

            var snapshot = ring.CopyRecent();
            Assert.That(snapshot.Length, Is.EqualTo(64));
            Assert.That(snapshot[0].EventName, Is.EqualTo("event-1"));
            Assert.That(snapshot[63].EventName, Is.EqualTo("event-64"));
            Assert.That(snapshot[0].SessionHash, Is.EqualTo(hash));
            Assert.That(ring.Record("unsafe", "lobby", "ok", "private-session").SessionHash, Is.Empty);
        }

        [Test]
        public void SupportFileContainsRedactedIdentifiersAndFlatTypedFields()
        {
            const string lobby = "private-lobby-1234";
            const string session = "private-session-21";
            const string ticket = "private-ticket-abcd";
            string root = Path.Combine(Application.temporaryCachePath, "ze-multiplayer-" + Guid.NewGuid().ToString("N"));
            var snapshot = new SessionSupportSnapshot { LobbyId = lobby, SessionId = session, ProtocolVersion = "91" };
            var fields = new[]
            {
                SessionSupportField.EnumValue("runPhase", RunPhase.Fighting),
                SessionSupportField.Metric("encounterIndex", 4),
                SessionSupportField.Identifier("reconnectTicketHash", ticket)
            };

            Assert.Throws<ArgumentException>(() => SessionSupportField.Metric("steamId", 1234));
            Assert.That(SessionSupportBundleWriter.TryCreateJson(snapshot, out _, out var overlap,
                new[] { SessionSupportField.Metric("seatCount", 3) }), Is.False);
            Assert.That(overlap, Does.Contain("overlapping"));

            string path = null;
            try
            {
                Assert.That(SessionSupportBundleWriter.TryWrite(snapshot, root, 65536, out path, out var error,
                    filePrefix: "consumer-support", extensions: fields), Is.True, error);
                string json = File.ReadAllText(path);
                Assert.That(json, Does.Not.Contain(lobby).And.Not.Contain(session).And.Not.Contain(ticket));
                Assert.That(json, Does.Contain(SessionSupportBundleWriter.HashIdentifier(lobby)));
                Assert.That(json, Does.Contain(SessionSupportBundleWriter.HashIdentifier(session)));
                Assert.That(json, Does.Contain(SessionSupportBundleWriter.HashIdentifier(ticket)));
                Assert.That(json, Does.Contain("\"runPhase\": \"Fighting\"").And.Contain("\"encounterIndex\": 4"));
                Assert.That(File.Exists(path + ".tmp"), Is.False);
            }
            finally
            {
                if (!string.IsNullOrEmpty(path)) File.Delete(path);
                string directory = Path.Combine(root, "SupportBundles");
                if (Directory.Exists(directory)) Directory.Delete(directory);
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }
    }
}
#endif
