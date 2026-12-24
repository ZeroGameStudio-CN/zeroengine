#if ZE_MULTIPLAYER_HAS_FESTIVAL
using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Festival;
using ZeroEngine.Multiplayer.Festival;

namespace ZeroEngine.Multiplayer.Tests.Festival
{
    public sealed class ReplicatedFestivalSyncTests
    {
        private static FestivalRuleDefinition[] CreateSampleRules()
        {
            return new[]
            {
                new FestivalRuleDefinition(
                    "christmas",
                    "圣诞节 | Winter%100",
                    priority: 100,
                    exclusivePrimary: true,
                    rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 20, 12, 30, peakMonth: 12, peakDay: 25) }),
                new FestivalRuleDefinition(
                    "winter_bonus",
                    "冬日彩蛋",
                    priority: 50,
                    exclusivePrimary: false,
                    rules: new IFestivalDateRule[] { new FixedGregorianRule(12, 24, 12, 30) }),
                new FestivalRuleDefinition(
                    "spring_festival",
                    "春节",
                    priority: 110,
                    exclusivePrimary: true,
                    rules: new IFestivalDateRule[] { new ChineseLunarRule(1, 1, daysBefore: 5, daysAfter: 7) })
            };
        }

        [Test]
        public void WireCodec_RoundTripsMultiEntryAndEscapedText_AndDowngradesUntrustedPeerClockByDefault()
        {
            var hostService = new FestivalService(
                CreateSampleRules(),
                new FixedFestivalClock(new DateTime(2026, 12, 25), FestivalClockTrust.Verified));

            ReplicatedFestivalState state = ReplicatedFestivalState.FromSnapshot(hostService.Current);
            string encoded = state.Encode();

            Assert.That(ReplicatedFestivalState.TryDecode(encoded, out ReplicatedFestivalState decoded), Is.True);
            Assert.That(decoded.ContentEquals(state), Is.True);
            Assert.That(decoded.ActiveFestivals.Count, Is.EqualTo(2));
            Assert.That(decoded.PrimaryFestivalId, Is.EqualTo("christmas"));
            Assert.That(decoded.ActiveFestivals[0].DisplayName, Is.EqualTo("圣诞节 | Winter%100"));

            FestivalSnapshot untrustedPeerSnapshot = decoded.ToSnapshot(preserveVerifiedClockTrust: false);
            Assert.That(untrustedPeerSnapshot.IsPrimary("christmas"), Is.True);
            Assert.That(untrustedPeerSnapshot.IsActive("winter_bonus"), Is.True);
            Assert.That(untrustedPeerSnapshot.IsPeakDay("christmas"), Is.True);
            Assert.That(untrustedPeerSnapshot.IsClockVerified, Is.False);

            FestivalSnapshot trustedServerSnapshot = decoded.ToSnapshot(preserveVerifiedClockTrust: true);
            Assert.That(trustedServerSnapshot.IsClockVerified, Is.True);
        }

        [Test]
        public void WireCodec_RejectsMalformedTruncatedAndOversizedPayloads()
        {
            Assert.That(ReplicatedFestivalState.TryDecode(null, out _), Is.False);
            Assert.That(ReplicatedFestivalState.TryDecode(string.Empty, out _), Is.False);
            Assert.That(ReplicatedFestivalState.TryDecode("ZEF2|20261225|0|0|0|1|2||0", out _), Is.False);
            Assert.That(ReplicatedFestivalState.TryDecode("ZEF1|20261225|0|0|0|1|2|christmas|0", out _), Is.False,
                "Empty active list cannot declare a primary festival id.");
            Assert.That(ReplicatedFestivalState.TryDecode("ZEF1|20261225|0|0|0|1|2||1", out _), Is.False,
                "Declared entry count must match line count.");
            Assert.That(ReplicatedFestivalState.TryDecode("ZEF1|99999999|0|0|0|1|2||0", out _), Is.False);
            Assert.That(ReplicatedFestivalState.TryDecode(new string('A', ReplicatedFestivalState.MaximumEncodedLength + 1), out _), Is.False);
        }

        [Test]
        public void SessionSyncBridge_SynchronizesHostToClientLateJoinLiveSwitchAndTeardownRestore()
        {
            var rules = CreateSampleRules();
            var hostClock = new FixedFestivalClock(new DateTime(2026, 12, 25));
            var clientClock = new FixedFestivalClock(new DateTime(2026, 6, 15));

            var hostService = new FestivalService(rules, hostClock);
            var clientService = new FestivalService(rules, clientClock);
            var lateClientService = new FestivalService(rules, new FixedFestivalClock(new DateTime(2026, 7, 1)));

            Assert.That(hostService.IsPrimary("christmas"), Is.True);
            Assert.That(clientService.Current.HasActiveFestival, Is.False);

            var delivered = new List<(uint epoch, uint seq, string payload)>();
            using var hostBridge = new FestivalSessionSyncBridge(hostService);
            using var clientBridge = new FestivalSessionSyncBridge(clientService);
            using var lateClientBridge = new FestivalSessionSyncBridge(lateClientService);

            clientBridge.StartClient();
            hostBridge.StartHost(epoch: 3u, (epoch, seq, payload) =>
            {
                delivered.Add((epoch, seq, payload));
                clientBridge.TryApplyEncodedRemoteState(epoch, seq, payload);
            });

            Assert.That(delivered.Count, Is.EqualTo(1));
            Assert.That(clientService.IsRemoteAuthorityActive, Is.True);
            Assert.That(clientService.IsPrimary("christmas"), Is.True);
            Assert.That(clientService.IsActive("winter_bonus"), Is.True);
            Assert.That(clientBridge.LastAppliedSequence, Is.EqualTo(1u));

            // Duplicate and stale epoch/sequence packets are rejected cleanly.
            Assert.That(clientBridge.TryApplyEncodedRemoteState(3u, 1u, delivered[0].payload), Is.False);
            Assert.That(clientBridge.TryApplyEncodedRemoteState(2u, 99u, delivered[0].payload), Is.False);

            // Late-joining client receives latest host state without rebroadcasting to existing clients.
            lateClientBridge.StartClient();
            Assert.That(hostBridge.TryBuildCurrentStateForPeer(out uint lateEpoch, out uint lateSeq, out string latePayload), Is.True);
            Assert.That(lateClientBridge.TryApplyEncodedRemoteState(lateEpoch, lateSeq, latePayload), Is.True);
            Assert.That(lateClientService.IsPrimary("christmas"), Is.True);
            Assert.That(delivered.Count, Is.EqualTo(1));

            // Host switches live to Spring Festival (e.g. debug override or midnight rollover) -> client updates immediately.
            hostService.SetDebugFestivalOverride("spring_festival");
            Assert.That(delivered.Count, Is.EqualTo(2));
            Assert.That(clientService.IsPrimary("spring_festival"), Is.True);
            Assert.That(clientService.Current.IsDebugOverride, Is.True);

            // Client opting out locally keeps festive visuals off until re-enabled.
            clientService.SetPreference(FestivalPreferenceState.Off);
            Assert.That(clientService.Current.HasActiveFestival, Is.False);
            clientService.SetPreference(FestivalPreferenceState.Auto);
            Assert.That(clientService.IsPrimary("spring_festival"), Is.True);

            // Stopping client bridge clears remote authority and restores local summer clock.
            clientBridge.Stop();
            Assert.That(clientService.IsRemoteAuthorityActive, Is.False);
            Assert.That(clientService.Current.HasActiveFestival, Is.False);
        }
    }
}
#endif
