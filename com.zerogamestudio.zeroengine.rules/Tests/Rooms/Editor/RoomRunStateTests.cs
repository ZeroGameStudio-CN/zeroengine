using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomRunStateTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static readonly BudgetGroupId Guaranteed = new BudgetGroupId(Id(100));
        private static readonly BudgetGroupId Optional = new BudgetGroupId(Id(101));
        private static readonly RunGenerationIdentity Identity = new RunGenerationIdentity(new GameModeId(Id(200)),
            new GenerationProfileId(Id(201)), "1", "content", "rules", "bindings");
        private static RoomDoorPlan Door(int cycle, int step, int index, int room, BudgetGroupId? group = null, bool optional = false)
        {
            var option = new RoomPlacementOption(cycle * 2 + step, index, new StageId(Id(300)), new RoomId(Id(room)));
            var demand = new RoomPlacementDemand(Id(1000 + cycle * 100 + step * 10 + index + (optional ? 5 : 0)),
                new PlacementRuleId(Id(400 + room)), new[] { option }, group, optional);
            return new RoomDoorPlan(new RoomPlacement(demand, option), "gold", conditionPolicyKey: optional ? "condition" : "",
                conditionalChange: optional ? ConditionalDoorChange.Replace : ConditionalDoorChange.None, isRandomChoice: !group.HasValue);
        }
        private static RoomPlanCycle Cycle(int cycle = 0) => new RoomPlanCycle(cycle, 2, new[]
        {
            Door(cycle, 1, 0, 3, Guaranteed), Door(cycle, 1, 1, 1),
            Door(cycle, 2, 0, 1), Door(cycle, 2, 1, 2), Door(cycle, 2, 1, 4, Optional, true)
        });
        private static SpecialRoomBudget Budget(bool cyclic = false) => new SpecialRoomBudget(1, 1, cyclic ? BudgetScope.Cycle : BudgetScope.Run);
        private static BudgetGroupLimit[] Groups(bool cyclic = false) => new[]
        {
            new BudgetGroupLimit(Guaranteed, 1, cyclic ? BudgetScope.Cycle : BudgetScope.Run),
            new BudgetGroupLimit(Optional, 1, cyclic ? BudgetScope.Cycle : BudgetScope.Run)
        };
        private static RoomRunState State(bool cyclic = false)
        {
            var state = new RoomRunState("run", Identity, 9, cyclic, Budget(cyclic), Groups(cyclic), cyclic ? new string('a', 64) : ""); state.AppendCycle(Cycle()); return state;
        }
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }
        private static void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; }
            throw new Exception("Invalid run mutation was accepted.");
        }
        private static void EnterFirst(RoomRunState state)
        {
            var doors = state.OfferNext("run", 0, Array.Empty<string>());
            state.CommitSelection("run", 1, doors[1].Placement.OpportunityId, 0, 8);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RefusedSpecialDoorIsStillConsumedAndSelectionCommitsOnce()
        {
            var state = State(); var doors = state.OfferNext("run", 0, Array.Empty<string>());
            Equal(true, state.CommitSelection("run", 1, doors[1].Placement.OpportunityId, 0, 8));
            Equal(false, state.CommitSelection("run", 1, doors[1].Placement.OpportunityId, 0, 8));
            Equal(1, state.CommittedStep);
            Equal(OpportunityState.Declined, state.Opportunities.Single(row => row.GroupId == Guaranteed).State);
            Reject(() => state.CommitSelection("run", 1, doors[0].Placement.OpportunityId, 0, 8));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ValidatingASelectionDoesNotCommitAFailedRoomLoad()
        {
            var state = State(); var doors = state.OfferNext("run", 0, Array.Empty<string>());
            state.ValidateSelection("run", 1, doors[0].Placement.OpportunityId, 0);
            Equal(0, state.CommittedStep);
            Equal(OpportunityState.Offered, state.Opportunities.Single(row => row.GroupId == Guaranteed).State);
            Reject(() => state.CommitSelection("run", 1, doors[0].Placement.OpportunityId, 0, 0));
            Equal(0, state.CommittedStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ConditionalDecisionIsFrozenAndUnpublishedFallbackRemains()
        {
            var state = State(); EnterFirst(state);
            string optional = Cycle().Doors.Single(row => row.Placement.Optional).Placement.OpportunityId;
            var doors = state.OfferNext("run", 8, new[] { optional });
            Equal(optional, doors[1].Placement.OpportunityId);
            Equal(optional, state.OfferNext("run", 8, Array.Empty<string>())[1].Placement.OpportunityId);
            Equal(OpportunityState.Offered, state.Opportunities.Single(row => row.Optional).State);
            state.CommitSelection("run", 2, doors[0].Placement.OpportunityId, 8, 9);
            Equal(OpportunityState.Declined, state.Opportunities.Single(row => row.Optional).State);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RejectedConditionalReservationExpiresWithoutErasingOrdinaryDoor()
        {
            var state = State(); EnterFirst(state);
            var doors = state.OfferNext("run", 8, Array.Empty<string>());
            Equal(new RoomId(Id(2)), doors[1].Placement.RoomId);
            Equal(OpportunityState.Expired, state.Opportunities.Single(row => row.Optional).State);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RestoreUsesCommittedOffersAndRejectsLedgerTampering()
        {
            var state = State(); EnterFirst(state); state.OfferNext("run", 8, Array.Empty<string>());
            var restored = RoomRunState.Restore("run", Identity, 9, false, Budget(), Groups(), state.Cycles, state.Offers, state.Selections, state.Opportunities);
            Equal(1, restored.CommittedStep); Equal(2, restored.Offers.Count);
            Equal(state.GetOfferedDoors(2)[1].Placement.RoomId, restored.GetOfferedDoors(2)[1].Placement.RoomId);
            var forged = state.Opportunities.Select(row => new RoomOpportunity(row.Id, row.RuleId, row.GroupId, row.RoomId,
                row.CycleIndex, row.GlobalStep, row.Optional, row.Optional ? OpportunityState.Offered : row.State));
            Reject(() => RoomRunState.Restore("run", Identity, 9, false, Budget(), Groups(), state.Cycles, state.Offers, state.Selections, forged));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OldRunAndOldRoomCannotAdvanceTheCurrentState()
        {
            var state = State(); EnterFirst(state);
            Reject(() => state.OfferNext("previous-run", 8, Array.Empty<string>()));
            Reject(() => state.OfferNext("run", 0, Array.Empty<string>()));
            Equal(1, state.Offers.Count); Equal(1, state.CommittedStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CyclesAppendOnlyAtCommittedBoundaryAndPreserveEarlierFingerprints()
        {
            var state = State(true); string initial = state.Cycles[0].Fingerprint;
            Reject(() => state.AppendCycle(Cycle(1))); EnterFirst(state);
            var doors = state.OfferNext("run", 8, Array.Empty<string>());
            state.CommitSelection("run", 2, doors[0].Placement.OpportunityId, 8, 9);
            state.AppendCycle(Cycle(1)); Equal(initial, state.Cycles[0].Fingerprint); Equal(2, state.Cycles.Count);
            var restored = RoomRunState.Restore("run", Identity, 9, true, Budget(true), Groups(true), state.Cycles, state.Offers, state.Selections, state.Opportunities,
                continuationWitnessId: state.ContinuationWitnessId);
            Equal(2, restored.Cycles.Count); Equal(2, restored.CommittedStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void IsolatedReplayPreservesTheSourceAndRestoresLiveRollback()
        {
            var source = State(true);
            EnterFirst(source);
            var original = source.OfferNext("run", 8, Array.Empty<string>());
            var replayed = source.ReplayFromStart(replay =>
            {
                replay.AppendCycle(source.Cycles[0]);
                EnterFirst(replay);
                replay.OfferNext("run", 8, Array.Empty<string>());
            });
            Equal(source.CommittedStep, replayed.CommittedStep);
            Equal(source.LastRoomEpoch, replayed.LastRoomEpoch);
            Equal(original[1].Placement.RoomId, replayed.GetOfferedDoors(2)[1].Placement.RoomId);
            Equal(OpportunityState.Expired, replayed.Opportunities.Single(row => row.Optional).State);

            replayed.CommitSelection("run", 2, original[0].Placement.OpportunityId, 8, 9);
            var invalidCycle = new RoomPlanCycle(1, 2, new[]
            {
                Door(1, 1, 0, 3, Guaranteed), Door(1, 1, 1, 1),
                Door(1, 2, 0, 3, Guaranteed), Door(1, 2, 1, 2)
            });
            int reserved = replayed.Opportunities.Count;
            Reject(() => replayed.AppendCycle(invalidCycle));
            Equal(reserved, replayed.Opportunities.Count);
            Equal(1, replayed.Cycles.Count);
            replayed.AppendCycle(Cycle(1));
            Equal(2, replayed.Cycles.Count);

            Reject(() => source.ReplayFromStart(replay =>
            {
                replay.AppendCycle(source.Cycles[0]);
                EnterFirst(replay);
                throw new InvalidOperationException("Rebuild interrupted.");
            }));
            Equal(1, source.CommittedStep);
            Equal(2, source.Offers.Count);
            Equal(1, source.Cycles.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CycleFingerprintIsCanonicalAndRecordsTheBaseVariant()
        {
            var original = Cycle(); var decisions = new Dictionary<string, string> { [Id(600)] = "" };
            var a = new RoomPlanCycle(0, 2, original.Doors, decisions);
            var b = new RoomPlanCycle(0, 2, original.Doors.Reverse(), decisions);
            Equal(a.Fingerprint, b.Fingerprint);
            Equal(false, a.Fingerprint == original.Fingerprint);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RestoringOutOfPlanAndGappedRecordsIsRejected()
        {
            var state = State();
            Reject(() => RoomRunState.Restore("run", Identity, 9, false, Budget(), Groups(), state.Cycles,
                new[] { new RoomOfferRecord(2, 1, 0, Array.Empty<string>()) }, Array.Empty<RoomSelectionRecord>(), state.Opportunities));
            Reject(() => RoomRunState.Restore("run", Identity, 9, false, Budget(), Groups(), state.Cycles,
                Array.Empty<RoomOfferRecord>(), new[] { new RoomSelectionRecord(1, Id(100), 2) }, state.Opportunities));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PrimitiveSaveRecordRestoresWithoutRerollingAndOwnsItsArrays()
        {
            var state = State(); EnterFirst(state); state.OfferNext("run", 8, Array.Empty<string>());
            var record = RoomRunRecordCodec.Capture(state, 1, 1, 1);
            var restored = RoomRunRecordCodec.Restore(record);
            Equal(state.Cycles[0].Fingerprint, restored.Cycles[0].Fingerprint);
            Equal(1, restored.CommittedStep); Equal(2, restored.Offers.Count);
            record.Cycles[0].Doors[0].RoomId = Id(999);
            Equal(state.Cycles[0].Fingerprint, restored.Cycles[0].Fingerprint);
            Reject(() => RoomRunRecordCodec.Restore(record));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void FutureSaveRecordIsClassifiedBeforeAnyGameplayStateIsCreated()
        {
            var record = RoomRunRecordCodec.Capture(State(), 0, 0, 0);
            record.PlanSchema++;
            Equal(SavedRunFormat.UnknownOrFuture, RoomRunRecordCodec.Classify(record));
            Reject(() => RoomRunRecordCodec.Restore(record));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void IncompleteRecordAndImpossibleCountersAreNeverTreatedAsMissing()
        {
            var record = RoomRunRecordCodec.Capture(State(), 0, 0, 0);
            record.Opportunities = null; Reject(() => RoomRunRecordCodec.Restore(record));
            record = RoomRunRecordCodec.Capture(State(), 0, 0, 0);
            record.EnteredRoomCount = 1; Reject(() => RoomRunRecordCodec.Restore(record));
            Equal(SavedRunFormat.Corrupt, RoomRunRecordCodec.Classify(null));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RestoredRoomGetsAFreshEpochWithoutRerollingItsExistingOffer()
        {
            var state = State(); EnterFirst(state);
            string optional = Cycle().Doors.Single(row => row.Placement.Optional).Placement.OpportunityId;
            var original = state.OfferNext("run", 8, new[] { optional });
            state.RebindRoomEpoch("run", 8, 9);
            Equal(1, state.CommittedStep); Equal(8L, state.Offers.Last().SourceRoomEpoch);
            Equal(optional, state.OfferNext("run", 9, Array.Empty<string>())[1].Placement.OpportunityId);
            Reject(() => state.ValidateSelection("run", 2, original[0].Placement.OpportunityId, 8));
            var record = RoomRunRecordCodec.Capture(state, 1, 1, 1);
            var restored = RoomRunRecordCodec.Restore(record);
            Equal(9L, restored.LastRoomEpoch);
            Equal(true, restored.CommitSelection("run", 2, original[0].Placement.OpportunityId, 9, 10));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OfferCreatedAfterAReloadRetainsItsEpochOnRestore()
        {
            var state = State(); EnterFirst(state); state.RebindRoomEpoch("run", 8, 11);
            state.OfferNext("run", 11, Array.Empty<string>());
            var restored = RoomRunRecordCodec.Restore(RoomRunRecordCodec.Capture(state, 1, 1, 1));
            Equal(11L, restored.LastRoomEpoch); Equal(11L, restored.Offers.Last().SourceRoomEpoch); Equal(1, restored.CommittedStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CyclicCheckpointCannotLoseItsContinuationWitness()
        {
            var state = State(true);
            var record = RoomRunRecordCodec.Capture(state, 0, 0, 0);
            Equal(state.ContinuationWitnessId, RoomRunRecordCodec.Restore(record).ContinuationWitnessId);
            record.ContinuationWitnessId = "";
            Reject(() => RoomRunRecordCodec.Restore(record));
        }
#if UNITY_EDITOR
        [Test]
#endif
        public void EndlessCheckpointSealsCompletedCyclesAndRestoresBothLayouts()
        {
            var state = State(true);
            EnterFirst(state);
            var options = state.OfferNext("run", state.LastRoomEpoch, Array.Empty<string>());
            state.CommitSelection("run", 2, options[0].Placement.OpportunityId, state.LastRoomEpoch, state.LastRoomEpoch + 1);
            var legacy = RoomRunRecordCodec.CaptureEndlessCheckpoint(state, 2, 2, 2);
            Equal(RunGenerationIdentity.CurrentStateSchema, legacy.StateSchema);
            Equal(2, RoomRunRecordCodec.Restore(legacy).CommittedStep);

            state.AppendCycle(Cycle(1));
            options = state.OfferNext("run", state.LastRoomEpoch, Array.Empty<string>());
            var boundary = RoomRunRecordCodec.CaptureEndlessCheckpoint(state, 2, 2, 2);
            Equal(RoomRunRecordCodec.ArchivedStateSchema, boundary.StateSchema);
            Equal(1, boundary.ArchivedCycleBlocks.Length);
            Equal(0, boundary.Selections.Length);
            string completed = boundary.ArchivedCycleBlocks[0];

            state.CommitSelection("run", 3, options[0].Placement.OpportunityId, state.LastRoomEpoch, state.LastRoomEpoch + 1);
            var checkpoint = RoomRunRecordCodec.CaptureEndlessCheckpoint(state, 3, 3, 1);
            Equal(completed, checkpoint.ArchivedCycleBlocks[0]);
            Equal(1, checkpoint.Selections.Length);

            var restored = RoomRunRecordCodec.Restore(checkpoint);
            Equal(3, restored.CommittedStep);
            Equal(state.LastRoomEpoch, restored.LastRoomEpoch);
            Equal(2, RoomRunRecordCodec.Restore(boundary).CommittedStep);
            Equal(3, RoomRunRecordCodec.ExpandArchivedHistory(checkpoint).Selections.Length);
            var recaptured = RoomRunRecordCodec.CaptureEndlessCheckpoint(restored, 3, 3, 1);
            Equal(true, ReferenceEquals(checkpoint.ArchivedCycleBlocks[0], recaptured.ArchivedCycleBlocks[0]));

            options = restored.OfferNext("run", restored.LastRoomEpoch, Array.Empty<string>());
            restored.CommitSelection("run", 4, options[0].Placement.OpportunityId, restored.LastRoomEpoch, restored.LastRoomEpoch + 1);
            restored.AppendCycle(Cycle(2));
            var nextCycle = RoomRunRecordCodec.CaptureEndlessCheckpoint(restored, 4, 4, 2);
            Equal(2, nextCycle.ArchivedCycleBlocks.Length);
            Equal(completed, nextCycle.ArchivedCycleBlocks[0]);
            Equal(4, RoomRunRecordCodec.Restore(nextCycle).CommittedStep);

            nextCycle.ArchivedCycleBlocks[1] = completed;
            Reject(() => RoomRunRecordCodec.Restore(nextCycle));
            Equal(3, RoomRunRecordCodec.Restore(checkpoint).CommittedStep);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ArchivedCheckpointRejectsCorruptionAndDoesNotAliasRestoredState()
        {
            var state = State(true);
            EnterFirst(state);
            var options = state.OfferNext("run", state.LastRoomEpoch, Array.Empty<string>());
            state.CommitSelection("run", 2, options[0].Placement.OpportunityId, state.LastRoomEpoch, state.LastRoomEpoch + 1);
            state.AppendCycle(Cycle(1));
            var checkpoint = RoomRunRecordCodec.CaptureEndlessCheckpoint(state, 2, 2, 2);
            var restored = RoomRunRecordCodec.Restore(checkpoint);
            string completed = checkpoint.ArchivedCycleBlocks[0];

            checkpoint.ArchivedCycleBlocks[0] = "AA==";
            Reject(() => RoomRunRecordCodec.Restore(checkpoint));
            Equal(completed, RoomRunRecordCodec.CaptureEndlessCheckpoint(restored, 2, 2, 2).ArchivedCycleBlocks[0]);

            checkpoint.ArchivedCycleBlocks = new[] { completed, completed };
            Equal(SavedRunFormat.Corrupt, RoomRunRecordCodec.Classify(checkpoint));
            Reject(() => RoomRunRecordCodec.Restore(checkpoint));
        }


    }
}
