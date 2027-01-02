using NUnit.Framework;
using ZeroEngine.Interaction.Multiplayer;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Interaction.Multiplayer.Tests
{
    public sealed class RoomInteractiveObjectRegistryTests
    {
        [Test]
        public void SharedFirstCome_EnforcesStockRevisionPriceAndIdempotency()
        {
            var host = new RoomInteractiveObjectRegistry(initialRoomEpoch: 2u);
            var client = new RoomInteractiveObjectRegistry(initialRoomEpoch: 2u);
            host.ObjectChanged += delta => Assert.That(client.TryApplyClientDelta(delta), Is.True);

            var shelf = new InteractiveObjectDescriptor(
                objectId: "Shop/Shelf_0",
                kindId: "shop.item",
                origin: InteractiveObjectOrigin.DynamicSpawned,
                ownershipPolicy: InteractiveOwnershipPolicy.SharedFirstCome,
                initialStock: 1,
                perSeatCap: 1,
                price: 100);
            Assert.That(host.TryRegister(shelf, out InteractiveObjectState reg), Is.True);
            Assert.That(reg.Revision, Is.EqualTo(1u));

            // Stale price or revision rejects cleanly.
            var actor0 = new NetworkEntityKey(new NetEntityId(10ul), 1u);
            var actor1 = new NetworkEntityKey(new NetEntityId(11ul), 1u);
            InteractiveClaimOutcome badPrice = host.TryClaim(2u, 0, actor0, "Shop/Shelf_0", requestId: 1ul, nowSeconds: 10.0, expectedPrice: 50);
            Assert.That(badPrice.Decision, Is.EqualTo(InteractiveClaimDecision.PriceMismatch));

            // Seat 0 claims successfully -> stock hits 0 -> retired.
            InteractiveClaimOutcome win = host.TryClaim(2u, 0, actor0, "Shop/Shelf_0", requestId: 2ul, nowSeconds: 10.0, expectedPrice: 100);
            Assert.That(win.Decision, Is.EqualTo(InteractiveClaimDecision.Accepted));
            Assert.That(win.RemainingStock, Is.EqualTo(0));

            // Duplicate retry by seat 0 with same requestId returns DuplicateAccepted without double-effect.
            InteractiveClaimOutcome dup = host.TryClaim(2u, 0, actor0, "Shop/Shelf_0", requestId: 2ul, nowSeconds: 10.5, expectedPrice: 100);
            Assert.That(dup.Decision, Is.EqualTo(InteractiveClaimDecision.DuplicateAccepted));

            // Seat 1 attempting to buy sold-out item gets Retired.
            InteractiveClaimOutcome lose = host.TryClaim(2u, 1, actor1, "Shop/Shelf_0", requestId: 3ul, nowSeconds: 11.0, expectedPrice: 100);
            Assert.That(lose.Decision, Is.EqualTo(InteractiveClaimDecision.Retired));

            Assert.That(client.TryGetState("Shop/Shelf_0", out InteractiveObjectState mirrorState), Is.True);
            Assert.That(mirrorState.IsRetired, Is.True);
        }

        [Test]
        public void PerSeatPersonal_AllowsEachSeatIndependentClaimUpToCap()
        {
            var registry = new RoomInteractiveObjectRegistry(initialRoomEpoch: 5u);
            var reward = new InteractiveObjectDescriptor(
                objectId: "GiftRoom/Reward_0",
                kindId: "gift.relic",
                origin: InteractiveObjectOrigin.DynamicSpawned,
                ownershipPolicy: InteractiveOwnershipPolicy.PerSeatPersonal,
                initialStock: -1,
                perSeatCap: 1);
            Assert.That(registry.TryRegister(reward, out _), Is.True);

            var actor0 = new NetworkEntityKey(new NetEntityId(1ul), 1u);
            var actor1 = new NetworkEntityKey(new NetEntityId(2ul), 1u);

            // Both seat 0 and seat 1 claim independently; neither blocks the other.
            Assert.That(registry.TryClaim(5u, 0, actor0, "GiftRoom/Reward_0", 1ul, 1.0).Decision, Is.EqualTo(InteractiveClaimDecision.Accepted));
            Assert.That(registry.TryClaim(5u, 1, actor1, "GiftRoom/Reward_0", 1ul, 1.5).Decision, Is.EqualTo(InteractiveClaimDecision.Accepted));

            // Second claim by seat 0 hits SeatCapReached.
            Assert.That(registry.TryClaim(5u, 0, actor0, "GiftRoom/Reward_0", 2ul, 2.0).Decision, Is.EqualTo(InteractiveClaimDecision.SeatCapReached));

            // Late-join baseline preserves per-seat claim counts.
            var lateMirror = new RoomInteractiveObjectRegistry(initialRoomEpoch: 1u);
            Assert.That(lateMirror.TryApplyClientBaseline(5u, registry.CopyBaseline()), Is.True);
            Assert.That(lateMirror.TryGetState("GiftRoom/Reward_0", out InteractiveObjectState restored), Is.True);
            Assert.That(restored.CanSeatClaim(0), Is.False);
            Assert.That(restored.CanSeatClaim(1), Is.False);
            Assert.That(restored.CanSeatClaim(2), Is.True);
        }

        [Test]
        public void PartyUnanimous_CommitsOnlyOnceAllEligibleSeatsReady()
        {
            var registry = new RoomInteractiveObjectRegistry(initialRoomEpoch: 1u);
            var door = new InteractiveObjectDescriptor(
                objectId: "Shop/ToBossDoor",
                kindId: "door.hidden_boss",
                origin: InteractiveObjectOrigin.RoomSceneStatic,
                ownershipPolicy: InteractiveOwnershipPolicy.PartyUnanimous,
                initialStock: 1,
                perSeatCap: 1);
            registry.TryRegister(door, out _);

            var actor0 = new NetworkEntityKey(new NetEntityId(1ul), 1u);
            var actor1 = new NetworkEntityKey(new NetEntityId(2ul), 1u);

            InteractiveClaimOutcome p0 = registry.TryClaim(1u, 0, actor0, "Shop/ToBossDoor", 1ul, 1.0, activeEligibleSeatCount: 2);
            Assert.That(p0.Decision, Is.EqualTo(InteractiveClaimDecision.PendingUnanimous));

            InteractiveClaimOutcome p1 = registry.TryClaim(1u, 1, actor1, "Shop/ToBossDoor", 2ul, 2.0, activeEligibleSeatCount: 2);
            Assert.That(p1.Decision, Is.EqualTo(InteractiveClaimDecision.Accepted));
        }

        [Test]
        public void RoomInteractiveObjectRegistry_GuardsDisconnectUnanimous_CrossSeatEviction_CrossTargetReplay_AndNaNClock()
        {
            var registry = new RoomInteractiveObjectRegistry(initialRoomEpoch: 1u, maxHistoryEntries: 32);
            var door = new InteractiveObjectDescriptor("Shop/Door", "door", InteractiveObjectOrigin.RoomSceneStatic, InteractiveOwnershipPolicy.PartyUnanimous, 1, 1);
            var box = new InteractiveObjectDescriptor("Shop/Box", "box", InteractiveObjectOrigin.RoomSceneStatic, InteractiveOwnershipPolicy.PerSeatPersonal, -1, 2, cooldownSeconds: 5.0);
            registry.TryRegister(door, out _);
            registry.TryRegister(box, out _);

            var a0 = new NetworkEntityKey(new NetEntityId(1ul), 1u);
            var a1 = new NetworkEntityKey(new NetEntityId(2ul), 1u);
            var a2 = new NetworkEntityKey(new NetEntityId(3ul), 1u);

            // Seat 0 votes, disconnects -> ClearSeatUnanimousVotes clears seat 0 so seat 1 alone cannot commit!
            Assert.That(registry.TryClaim(1u, 0, a0, "Shop/Door", 1ul, 1.0, activeEligibleSeatCount: 3).Decision, Is.EqualTo(InteractiveClaimDecision.PendingUnanimous));
            Assert.That(registry.ClearSeatUnanimousVotes(0), Is.EqualTo(1));
            Assert.That(registry.TryClaim(1u, 1, a1, "Shop/Door", 1ul, 2.0, activeEligibleSeatCount: 2).Decision, Is.EqualTo(InteractiveClaimDecision.PendingUnanimous));
            Assert.That(registry.TryClaim(1u, 2, a2, "Shop/Door", 1ul, 3.0, activeEligibleSeatCount: 2).Decision, Is.EqualTo(InteractiveClaimDecision.Accepted));

            // NaN / Infinity nowSeconds is rejected and does not break cooldowns.
            Assert.That(registry.TryClaim(1u, 0, a0, "Shop/Box", 10ul, double.NaN).Decision, Is.EqualTo(InteractiveClaimDecision.InvalidRequest));
            Assert.That(registry.TryClaim(1u, 0, a0, "Shop/Box", 11ul, 10.0).Decision, Is.EqualTo(InteractiveClaimDecision.Accepted));
            Assert.That(registry.TryClaim(1u, 0, a0, "Shop/Box", 12ul, 11.0).Decision, Is.EqualTo(InteractiveClaimDecision.CooldownActive));

            // Failed probes from seat 1 cannot evict seat 0's committed receipt, and reusing reqId on another target fails closed.
            for (ulong i = 1; i <= 200; i++)
                registry.TryClaim(1u, 1, a1, "Shop/Missing", i, 12.0);
            Assert.That(registry.TryClaim(1u, 0, a0, "Shop/Box", 11ul, 12.0).Decision, Is.EqualTo(InteractiveClaimDecision.DuplicateAccepted));
            InteractiveClaimOutcome crossTarget = registry.TryClaim(1u, 0, a0, "Shop/Door", 11ul, 12.0);
            Assert.That(crossTarget.IsSuccess, Is.False);
            Assert.That(crossTarget.Decision, Is.EqualTo(InteractiveClaimDecision.InvalidRequest));

            // PartyUnanimous: duplicate pending vote preserves Revision; failed/throwing commit never mutates UnanimousReadySeats.
            var gate = new InteractiveObjectDescriptor("Shop/Gate", "door", InteractiveObjectOrigin.RoomSceneStatic, InteractiveOwnershipPolicy.PartyUnanimous, 1, 1);
            Assert.That(registry.TryRegister(gate, out _), Is.True);
            int changeEvents = 0;
            registry.ObjectChanged += state => { if (state.ObjectId == "Shop/Gate") changeEvents++; };
            InteractiveClaimOutcome vote0 = registry.TryClaim(1u, 0, a0, "Shop/Gate", 30ul, 20.0, activeEligibleSeatCount: 2);
            Assert.That(vote0.Decision, Is.EqualTo(InteractiveClaimDecision.PendingUnanimous));
            uint revAfterVote0 = vote0.ResultRevision;
            int eventsAfterVote0 = changeEvents;
            InteractiveClaimOutcome dupVote0 = registry.TryClaim(1u, 0, a0, "Shop/Gate", 31ul, 21.0, activeEligibleSeatCount: 2);
            Assert.That(dupVote0.Decision, Is.EqualTo(InteractiveClaimDecision.PendingUnanimous));
            Assert.That(dupVote0.ResultRevision, Is.EqualTo(revAfterVote0));
            Assert.That(changeEvents, Is.EqualTo(eventsAfterVote0));

            InteractiveClaimOutcome failCommit = registry.TryClaim(
                1u, 1, a1, "Shop/Gate", 32ul, 22.0, expectedRevision: revAfterVote0, activeEligibleSeatCount: 2,
                commitBusinessEffect: (_, _) => InteractiveCommitResult.Fail("no_key"));
            Assert.That(failCommit.Decision, Is.EqualTo(InteractiveClaimDecision.BusinessRejected));
            Assert.That(registry.TryGetState("Shop/Gate", out InteractiveObjectState afterFail), Is.True);
            Assert.That(afterFail.UnanimousReadySeats, Is.EqualTo(new[] { 0 }));
            Assert.That(afterFail.Revision, Is.EqualTo(revAfterVote0));
        }
    }
}
