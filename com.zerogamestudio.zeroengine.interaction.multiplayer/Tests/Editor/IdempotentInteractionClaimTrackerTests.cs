using NUnit.Framework;
using ZeroEngine.Interaction.Multiplayer;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Interaction.Multiplayer.Tests
{
    public sealed class IdempotentInteractionClaimTrackerTests
    {
        [Test]
        public void TryClaim_EnforcesSingleWinnerIdempotentReplayAndOwnerRestriction()
        {
            var tracker = new IdempotentInteractionClaimTracker(stateEpoch: 1u);
            var pickup = new NetworkEntityKey(new NetEntityId(50), 1u);
            var personalPickup = new NetworkEntityKey(new NetEntityId(51), 1u);
            var actor1 = new NetworkEntityKey(new NetEntityId(1), 1u);
            var actor2 = new NetworkEntityKey(new NetEntityId(2), 1u);

            Assert.That(tracker.RegisterTarget(pickup, rewardKey: "gold_100"), Is.True);
            Assert.That(tracker.RegisterTarget(personalPickup, rewardKey: "relic_A", restrictedOwner: actor1), Is.True);

            int commitCount = 0;
            InteractionClaimOutcome first = tracker.TryClaim(1u, actor1, pickup, requestId: 1001ul, (_, _, _) =>
            {
                commitCount++;
                return true;
            });
            Assert.That(first.Decision, Is.EqualTo(InteractionClaimDecision.Accepted));
            Assert.That(first.WinnerActor, Is.EqualTo(actor1));
            Assert.That(commitCount, Is.EqualTo(1));

            // Replayed same (actor, requestId) returns DuplicateAccepted without committing again.
            InteractionClaimOutcome replay = tracker.TryClaim(1u, actor1, pickup, requestId: 1001ul, (_, _, _) =>
            {
                commitCount++;
                return true;
            });
            Assert.That(replay.Decision, Is.EqualTo(InteractionClaimDecision.DuplicateAccepted));
            Assert.That(commitCount, Is.EqualTo(1));

            // Competing peer loses cleanly.
            InteractionClaimOutcome loser = tracker.TryClaim(1u, actor2, pickup, requestId: 2001ul);
            Assert.That(loser.Decision, Is.EqualTo(InteractionClaimDecision.AlreadyClaimedByOther));
            Assert.That(loser.WinnerActor, Is.EqualTo(actor1));

            // Personal owner restriction rejects other actor.
            InteractionClaimOutcome stolen = tracker.TryClaim(1u, actor2, personalPickup, requestId: 2002ul);
            Assert.That(stolen.Decision, Is.EqualTo(InteractionClaimDecision.UnauthorizedActor));

            // Stale epoch rejected.
            InteractionClaimOutcome stale = tracker.TryClaim(99u, actor1, personalPickup, requestId: 1002ul);
            Assert.That(stale.Decision, Is.EqualTo(InteractionClaimDecision.StaleEpoch));
        }
    }
}
