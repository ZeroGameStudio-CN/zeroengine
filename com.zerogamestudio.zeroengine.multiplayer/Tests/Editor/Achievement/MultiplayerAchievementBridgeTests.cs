#if ZE_MULTIPLAYER_HAS_ACHIEVEMENT
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Achievement;
using ZeroEngine.Multiplayer.Achievement;

namespace ZeroEngine.Multiplayer.Tests.Achievement
{
    public sealed class MultiplayerAchievementBridgeTests
    {
        private sealed class FakeProvider : IAchievementProvider
        {
            public readonly List<string> Unlocked = new();
            public bool Initialize() => true;
            public void Unlock(string id) => Unlocked.Add(id);
            public void SetProgress(string id, float progress) { }
        }

        [Test]
        public void ReplicatedAchievementGate_EnforcesPlayerScopeAndIdempotency()
        {
            var provider = new FakeProvider();
            var gate = new ReplicatedAchievementGate(provider, localPlayerKey: "p1");

            var otherSeat = new AchievementTriggerReceipt("trig-1", "ach.boss", "p2");
            Assert.That(gate.ApplyAuthoritativeTrigger(otherSeat), Is.EqualTo(AchievementGateOutcome.NotAddressedToLocalPlayer));
            Assert.That(provider.Unlocked, Is.Empty);

            var localTrigger = new AchievementTriggerReceipt("trig-2", "ach.boss", "p1");
            Assert.That(gate.ApplyAuthoritativeTrigger(localTrigger), Is.EqualTo(AchievementGateOutcome.Applied));
            Assert.That(gate.ApplyAuthoritativeTrigger(localTrigger), Is.EqualTo(AchievementGateOutcome.DuplicateIgnored));
            Assert.That(provider.Unlocked, Is.EqualTo(new[] { "ach.boss" }));

            // Conflicting payload under same triggerId is rejected.
            var conflict = new AchievementTriggerReceipt("trig-2", "ach.other", "p1");
            Assert.That(gate.ApplyAuthoritativeTrigger(conflict), Is.EqualTo(AchievementGateOutcome.RejectedConflictingDuplicate));
        }
    }
}
#endif
