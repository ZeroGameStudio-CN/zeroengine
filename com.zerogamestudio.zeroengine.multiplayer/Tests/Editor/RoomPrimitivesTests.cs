using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Protocol;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests
{
    public sealed class RoomPrimitivesTests
    {
        [Test]
        public void DeterministicRngStream_IsOrderIndependentAcrossDerivedKeysAndRestorable()
        {
            var root = new DeterministicSeedScope(0x123456789ABCDEF0UL, roomEpoch: 4u, domain: "room-init");
            DeterministicRngStream sA1 = root.DeriveChild("block-a").CreateStream();
            DeterministicRngStream sB1 = root.DeriveChild("block-b").CreateStream();

            // Draw many values from A first, then from B — must match drawing B first on a fresh instance.
            uint[] aSeq = { sA1.NextUInt(), sA1.NextUInt(), sA1.NextUInt() };
            DeterministicRngState aCheckpoint = sA1.CaptureState();
            uint aAfterCheckpoint = sA1.NextUInt();

            DeterministicRngStream sB2 = root.DeriveChild("block-b").CreateStream();
            Assert.That(sB1.NextInt(10, 100), Is.EqualTo(sB2.NextInt(10, 100)));
            Assert.That(sB1.NextDouble(), Is.EqualTo(sB2.NextDouble()));

            DeterministicRngStream sA2 = root.DeriveChild("block-a").CreateStream();
            Assert.That(new[] { sA2.NextUInt(), sA2.NextUInt(), sA2.NextUInt() }, Is.EqualTo(aSeq));

            DeterministicRngStream aRestored = DeterministicRngStream.Restore(aCheckpoint);
            Assert.That(aRestored.NextUInt(), Is.EqualTo(aAfterCheckpoint));

            // Different epoch produces different stream.
            DeterministicRngStream nextEpoch = DeterministicRngStream.Create(0x123456789ABCDEF0UL, 5u, "room-init", "block-a");
            Assert.That(nextEpoch.NextUInt(), Is.Not.EqualTo(aSeq[0]));

            // Weighted index and shuffle are deterministic.
            var weights = new[] { 0, 10, 0, 20 };
            DeterministicRngStream w1 = root.DeriveChild("weights").CreateStream();
            DeterministicRngStream w2 = root.DeriveChild("weights").CreateStream();
            for (int i = 0; i < 32; i++)
            {
                int idx1 = w1.NextWeightedIndex(weights);
                int idx2 = w2.NextWeightedIndex(weights);
                Assert.That(idx1, Is.EqualTo(idx2));
                Assert.That(idx1 == 1 || idx1 == 3, Is.True);
            }

            var list1 = new List<int> { 1, 2, 3, 4, 5, 6 };
            var list2 = new List<int> { 1, 2, 3, 4, 5, 6 };
            root.DeriveChild("shuffle").CreateStream().Shuffle(list1);
            root.DeriveChild("shuffle").CreateStream().Shuffle(list2);
            Assert.That(list1, Is.EqualTo(list2));
        }

        [Test]
        public void EncounterAuthorityController_SupportsNestedSubEncountersAndFailureSettlements()
        {
            var host = new EncounterAuthorityController(initialRoomEpoch: 3u);
            var client = new EncounterAuthorityController(initialRoomEpoch: 3u);
            var observed = new List<EncounterStateSnapshot>();
            host.EncounterStateChanged += snap =>
            {
                observed.Add(snap);
                Assert.That(client.TryApplyRemoteSnapshot(snap), Is.True);
            };

            // Nested hidden-boss / lab fight inside a traversal room permits combat spawn while Active.
            Assert.That(host.IsCombatSpawnPermitted(3u), Is.False);
            Assert.That(host.TryRegisterEncounter("nested-boss", EncounterScopeKind.NestedSubEncounter, out _), Is.True);
            Assert.That(host.TryOpenGate("nested-boss", out _), Is.True);
            Assert.That(host.TryStartEncounter("nested-boss", out EncounterStateSnapshot started, initialSubPhase: 1), Is.True);
            Assert.That(started.Phase, Is.EqualTo(EncounterPhase.Active));
            Assert.That(host.IsCombatSpawnPermitted(3u), Is.True);
            Assert.That(client.IsCombatSpawnPermitted(3u), Is.True);

            // Boss phase 1 -> 2 transition propagates cleanly.
            Assert.That(host.TrySetSubPhase("nested-boss", 2, out EncounterStateSnapshot phase2, "phase_two"), Is.True);
            Assert.That(phase2.SubPhase, Is.EqualTo(2));

            // Challenge failure (FailedObjective) settles cleanly, opens exits, and withholds clear rewards (no softlock!).
            Assert.That(host.TrySettle("nested-boss", EncounterSettlementOutcome.FailedObjective, out EncounterStateSnapshot failed, reasonCode: "ally_died"), Is.True);
            Assert.That(failed.IsSettled, Is.True);
            Assert.That(failed.Outcome, Is.EqualTo(EncounterSettlementOutcome.FailedObjective));
            Assert.That(failed.OpensRoomExits, Is.True);
            Assert.That(failed.GrantsClearRewards, Is.False);
            Assert.That(host.IsCombatSpawnPermitted(3u), Is.False);

            // Settled encounter is immutable; stale replay on client is rejected.
            Assert.That(host.TrySettle("nested-boss", EncounterSettlementOutcome.Cleared, out _), Is.False);
            Assert.That(client.TryApplyRemoteSnapshot(started), Is.False);
            Assert.That(client.TryGetEncounter("nested-boss", out EncounterStateSnapshot clientSnap), Is.True);
            Assert.That(clientSnap.Outcome, Is.EqualTo(EncounterSettlementOutcome.FailedObjective));
            Assert.That(observed.Count, Is.EqualTo(5));
        }

        [Test]
        public void SynchronizedEncounterTimer_FreezesDuringCoopPauseAndSupportsSyncedTimeScale()
        {
            var pause = new CoopSessionPauseController(new SessionId("sess-1"), stateEpoch: 1u);
            var hostTimer = new SynchronizedEncounterTimer(roomEpoch: 2u, timerId: "survive-main", pauseController: pause);
            var clientTimer = new SynchronizedEncounterTimer(roomEpoch: 2u, timerId: "survive-main", pauseController: pause);

            SynchronizedTimerSnapshot start = hostTimer.StartHost(EncounterTimerMode.Countdown, durationSeconds: 10.0, clockSeconds: 100.0);
            Assert.That(clientTimer.TryApplyRemoteSnapshot(start, localClockSeconds: 100.0), Is.True);

            // Advance 2s normally.
            hostTimer.TickHost(2.0, clockSeconds: 102.0, out bool completed);
            Assert.That(completed, Is.False);
            Assert.That(hostTimer.ElapsedSeconds, Is.EqualTo(2.0).Within(1e-6));
            Assert.That(clientTimer.GetProjectedRemaining(102.0), Is.EqualTo(8.0).Within(1e-6));

            // Acquire session pause -> timer freezes (zero free countdown during pause!).
            Assert.That(pause.TryAcquireHostPauseReason("team_pause", out _), Is.True);
            bool stateChanged = hostTimer.TickHost(5.0, clockSeconds: 107.0, out completed);
            Assert.That(stateChanged, Is.True);
            Assert.That(completed, Is.False);
            Assert.That(hostTimer.State, Is.EqualTo(EncounterTimerState.Paused));
            Assert.That(hostTimer.ElapsedSeconds, Is.EqualTo(2.0).Within(1e-6));

            // Release pause and apply 5x party speed multiplier (e.g. TimePickup).
            Assert.That(pause.TryReleaseHostPauseReason("team_pause", out _), Is.True);
            Assert.That(hostTimer.SetHostTimeScale(5f, clockSeconds: 108.0, out SynchronizedTimerSnapshot fastSnap), Is.True);
            Assert.That(clientTimer.TryApplyRemoteSnapshot(fastSnap, localClockSeconds: 108.0), Is.True);

            // 1.6s unscaled * 5x = 8.0s -> reaches 10.0s completion cleanly.
            hostTimer.TickHost(1.6, clockSeconds: 109.6, out completed);
            Assert.That(completed, Is.True);
            Assert.That(hostTimer.State, Is.EqualTo(EncounterTimerState.Completed));
            Assert.That(hostTimer.RemainingSeconds, Is.EqualTo(0.0));
        }

        [Test]
        public void PartyPresenceGate_WaitsForAllActiveSeatsAndAutoReevaluatesOnDisconnectOrDowned()
        {
            var gate = new PartyPresenceGate(roomEpoch: 1u, gateId: "survive-fence", policy: PartyPresencePolicy.AllActiveSeats);
            gate.SetSeatState(0, PartyPresenceSeatState.Active);
            gate.SetSeatState(1, PartyPresenceSeatState.Active);

            PartyPresenceGateStatus s1 = gate.SetSeatInside(0, true);
            Assert.That(s1.IsSatisfied, Is.False);
            Assert.That(s1.PresentSeatCount, Is.EqualTo(1));
            Assert.That(s1.EligibleSeatCount, Is.EqualTo(2));

            // If seat 1 disconnects or goes dormant, gate auto-reevaluates and satisfies immediately!
            PartyPresenceGateStatus s2 = gate.SetSeatState(1, PartyPresenceSeatState.Disconnected);
            Assert.That(s2.IsSatisfied, Is.True);
            Assert.That(s2.EligibleSeatCount, Is.EqualTo(1));

            // Test AnySeatWithCountdown pauses during session pause.
            bool paused = false;
            var timedGate = new PartyPresenceGate(
                roomEpoch: 2u,
                gateId: "boss-door",
                policy: PartyPresencePolicy.AnySeatWithCountdown,
                countdownSeconds: 3.0,
                isSessionPaused: () => paused);
            timedGate.SetSeatState(0, PartyPresenceSeatState.Active);
            timedGate.SetSeatState(1, PartyPresenceSeatState.Active);
            timedGate.SetSeatInside(0, true);

            paused = true;
            Assert.That(timedGate.Tick(5.0).IsSatisfied, Is.False);
            paused = false;
            Assert.That(timedGate.Tick(2.0).IsSatisfied, Is.False);
            Assert.That(timedGate.Tick(1.1).IsSatisfied, Is.True);
        }

        [Test]
        public void SessionAuthorityScope_AndSideEffectGuard_FailClosedForGuestsAndIsolateSoloSaves()
        {
            var scope = new SessionAuthorityScope();
            Assert.That(scope.IsLocalOwned, Is.True);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.LocalSaveWrite).Allowed, Is.True);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.LocalPresentationOnly, isLocalActorOwned: false).Allowed, Is.False);

            // Entering GuestPending immediately locks world/save/narrative/combat writes.
            Assert.That(scope.EnterGuestPending(new SessionId("s-1"), 1u), Is.True);
            Assert.That(scope.IsGuestPending, Is.True);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.WorldSimulation).Allowed, Is.False);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.LocalSaveWrite).Allowed, Is.False);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.LocalPresentationOnly, isLocalActorOwned: true).Allowed, Is.True);

            // Promoting with mismatched epoch fails closed.
            Assert.That(scope.PromoteGuestReadOnly(new SessionId("s-1"), 2u), Is.False);
            Assert.That(scope.PromoteGuestReadOnly(new SessionId("s-1"), 1u), Is.True);
            Assert.That(scope.Mode, Is.EqualTo(SessionAuthorityMode.GuestReadOnly));

            // Exiting restores LocalOwned cleanly.
            Assert.That(scope.ExitToLocalOwned(), Is.True);
            Assert.That(scope.IsLocalOwned, Is.True);

            // HostAuthoritative allows world/combat/transition, but still blocks direct solo save & solo narrative writes.
            Assert.That(scope.EnterHostAuthoritative(new SessionId("s-2"), 2u), Is.True);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.WorldSimulation).Allowed, Is.True);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.CombatAuthority).Allowed, Is.True);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.LocalSaveWrite).Allowed, Is.False);
            Assert.That(MultiplayerSideEffectGuard.Evaluate(scope, SideEffectCategory.NarrativeStateMutation).Allowed, Is.False);
        }

        [Test]
        public void RoomPrimitives_HardenedEdgeCases_PresenceScopeTimerRngAndEncounter()
        {
            // Important #6: SetSeatInside(removedSeat, false) does not resurrect phantom seat; Infinite countdown falls back.
            var gate = new PartyPresenceGate(1u, "door", PartyPresencePolicy.AllActiveSeats, countdownSeconds: double.PositiveInfinity);
            gate.SetSeatState(0, PartyPresenceSeatState.Active);
            gate.SetSeatState(1, PartyPresenceSeatState.Active);
            gate.RemoveSeat(1);
            gate.SetSeatInside(1, false);
            PartyPresenceGateStatus status = gate.SetSeatInside(0, true);
            Assert.That(status.EligibleSeatCount, Is.EqualTo(1));
            Assert.That(status.IsSatisfied, Is.True);

            // Important #7: GuestReadOnly -> EnterGuestPending on same session+epoch transitions back to GuestPending.
            var scope = new SessionAuthorityScope();
            var sid = new SessionId("s-reconnect");
            Assert.That(scope.EnterGuestPending(sid, 2u), Is.True);
            Assert.That(scope.PromoteGuestReadOnly(sid, 2u), Is.True);
            int changes = 0;
            scope.ScopeChanged += (_, _, _) => changes++;
            Assert.That(scope.EnterGuestPending(sid, 2u), Is.True);
            Assert.That(scope.Mode, Is.EqualTo(SessionAuthorityMode.GuestPending));
            Assert.That(changes, Is.EqualTo(1));

            // Important #10: Revision == 0 remote timer snapshots rejected; Stopwatch overflow guarded.
            var clientTimer = new SynchronizedEncounterTimer(1u, "t", maxClientExtrapolationSeconds: double.PositiveInfinity);
            var zeroRev = new SynchronizedTimerSnapshot(1u, "t", EncounterTimerMode.Countdown, EncounterTimerState.Completed, 0ul, 10.0, 10.0, 1.0, 1f);
            Assert.That(clientTimer.TryApplyRemoteSnapshot(zeroRev, 1.0), Is.False);
            var swTimer = new SynchronizedEncounterTimer(1u, "sw");
            swTimer.StartHost(EncounterTimerMode.Stopwatch, 0.0, 1.0, 10f);
            swTimer.TickHost(double.MaxValue, 2.0, out _);
            Assert.That(double.IsInfinity(swTimer.ElapsedSeconds), Is.False);
            Assert.DoesNotThrow(() => swTimer.ExportSnapshot());

            // Minor: NextBool(NaN) does not consume PRNG state; Encounter rejects ScopeKind mutation and phase regression.
            DeterministicRngStream rng = DeterministicRngStream.Create(42ul, 1u, "edge");
            DeterministicRngState before = rng.CaptureState();
            Assert.That(rng.NextBool(double.NaN), Is.False);
            Assert.That(rng.CaptureState(), Is.EqualTo(before));

            var encClient = new EncounterAuthorityController(1u);
            var activeSnap = new EncounterStateSnapshot(new EncounterIdentity(1u, "e1", EncounterScopeKind.RoomPrimary), EncounterPhase.Active, EncounterSettlementOutcome.None, 2ul);
            Assert.That(encClient.TryApplyRemoteSnapshot(activeSnap), Is.True);
            var badScope = new EncounterStateSnapshot(new EncounterIdentity(1u, "e1", EncounterScopeKind.NestedSubEncounter), EncounterPhase.Active, EncounterSettlementOutcome.None, 3ul);
            Assert.That(encClient.TryApplyRemoteSnapshot(badScope), Is.False);
            var regressPhase = new EncounterStateSnapshot(new EncounterIdentity(1u, "e1", EncounterScopeKind.RoomPrimary), EncounterPhase.Idle, EncounterSettlementOutcome.None, 4ul);
            Assert.That(encClient.TryApplyRemoteSnapshot(regressPhase), Is.False);

            // PublishSyncSnapshot emits monotonic running heartbeat revisions so clients track elapsed > 2s.
            var hostTimer = new SynchronizedEncounterTimer(1u, "boss-sync", maxClientExtrapolationSeconds: 2.0);
            var remoteTimer = new SynchronizedEncounterTimer(1u, "boss-sync", maxClientExtrapolationSeconds: 2.0);
            SynchronizedTimerSnapshot startSnap = hostTimer.StartHost(EncounterTimerMode.Countdown, 60.0, 100.0);
            Assert.That(remoteTimer.TryApplyRemoteSnapshot(startSnap, 100.0), Is.True);
            hostTimer.TickHost(10.0, 110.0, out _);
            Assert.That(hostTimer.PublishSyncSnapshot(110.0, out SynchronizedTimerSnapshot heartbeat), Is.True);
            Assert.That(heartbeat.Revision, Is.GreaterThan(startSnap.Revision));
            Assert.That(remoteTimer.TryApplyRemoteSnapshot(heartbeat, 110.0), Is.True);
            Assert.That(remoteTimer.GetProjectedRemaining(110.0), Is.EqualTo(50.0).Within(0.001));
            Assert.That(remoteTimer.GetProjectedRemaining(111.5), Is.EqualTo(48.5).Within(0.001));
        }
    }
}
