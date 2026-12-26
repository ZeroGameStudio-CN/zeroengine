using System;
using System.Collections.Generic;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomModeContextTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static readonly RoomId Room = new RoomId(Id(1));
        private static readonly GameModeId Mode = new GameModeId(Id(2));
        private static readonly StageId Stage = new StageId(Id(3));
        private static readonly RoomTagSet Tags = new RoomTagSet(Array.Empty<RoomTagId>());
        private static void Equal<T>(T expected, T actual)
        { if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}."); }
        private static void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; }
            throw new InvalidOperationException("An invalid context was accepted.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ModePreparationAreaDoesNotInventAnActiveRun()
        {
            var lobby = new RoomContext(Room, Tags, RoomPhase.Trading, 3, modeId: Mode, stageId: Stage, gameplayContextKey: "chapter.1");
            Equal(true, lobby.HasActiveMode); Equal(false, lobby.HasActiveRun);
            Equal(true, new RoomContextClause(modes: new[] { Mode }, stages: new[] { Stage },
                activeRun: ActiveRunRequirement.NoActiveRun).Matches(lobby));
            Equal(false, new RoomContextClause(activeRun: ActiveRunRequirement.ActiveRun).Matches(lobby));
            Equal(false, new RoomContextClause(minProgressStep: 0).Matches(lobby));
            Reject(() => new RoomContext(Room, Tags, RoomPhase.Trading, 3, modeId: Mode, stageId: Stage, progressStep: 1));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void StageAndEntryCountersCanBelongToAModeFlowOutsideARun()
        {
            var context = new RoomContext(Room, Tags, RoomPhase.Trading, 3, modeId: Mode, stageId: Stage);
            var snapshot = new RoomFlowSnapshot(context, 1, 4);
            Equal(true, new RoomProgressQuery(RoomProgressCoordinate.StageRoomCount, 1, 1).Matches(snapshot));
            Equal(true, new RoomProgressQuery(RoomProgressCoordinate.EnteredRoomCount, 4, 4).Matches(snapshot));
            Equal(false, new RoomProgressQuery(RoomProgressCoordinate.PlanStep, 0, 0).Matches(snapshot));
            Reject(() => new RoomFlowSnapshot(new RoomContext(Room, Tags, RoomPhase.Trading, 3), 0, 1));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TutorialAndOrdinaryStagesCanShareGameplayChapterConditions()
        {
            var ordinary = new RoomFlowSnapshot(new RoomContext(Room, Tags, RoomPhase.Combat, 3, "run", Mode, Stage, 1, "chapter.1"), 1, 1);
            var tutorial = new RoomFlowSnapshot(new RoomContext(Room, Tags, RoomPhase.Combat, 7, "lesson", new GameModeId(Id(4)),
                new StageId(Id(5)), 6, "chapter.1"), 1, 6);
            var condition = new RoomContextClause(gameplayContexts: new[] { "chapter.1" });
            var count = new RoomProgressQuery(RoomProgressCoordinate.StageRoomCount, 1, 1);
            Equal(true, condition.Matches(ordinary.Context) && count.Matches(ordinary));
            Equal(true, condition.Matches(tutorial.Context) && count.Matches(tutorial));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void MissingGameplayKeysAndUnownedStagesAreRejected()
        {
            Reject(() => new RoomContextClause(gameplayContexts: new[] { "" }));
            Reject(() => new RoomContext(Room, Tags, RoomPhase.None, 1, stageId: Stage));
            Reject(() => new RoomContext(Room, Tags, RoomPhase.None, 1, runId: "unowned-run"));
            Reject(() => new RoomContext(Room, Tags, RoomPhase.None, 1, modeId: Mode, gameplayContextKey: " "));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ModeTimerDoesNotStartForAPreparationAreaWithoutARun()
        {
            var mode = new RoomModeDefinition(Mode, "fixed", "1", null, "", "", "", "",
                new Dictionary<string, RoomId>(), RoomTagQuery.Unrestricted, new[] { RoomPhase.Trading });
            Equal(false, mode.CountsGameplayTime(new RoomContext(Room, Tags, RoomPhase.Trading, 1, modeId: Mode)));
            Equal(true, mode.CountsGameplayTime(new RoomContext(Room, Tags, RoomPhase.Trading, 1, "run", Mode)));
        }
    }
}
