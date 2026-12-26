using System;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomFlowSnapshotTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void StageRoomCountRemainsIndependentOfGlobalAndEnteredProgress()
        {
            var context = new RoomContext(new RoomId(Id(1)), new RoomTagSet(Array.Empty<RoomTagId>()), RoomPhase.Combat,
                2, "run", new GameModeId(Id(2)), new StageId(Id(3)), 65);
            var snapshot = new RoomFlowSnapshot(context, 1, 62);
            Equal(true, new RoomProgressQuery(RoomProgressCoordinate.StageRoomCount, 1, 1).Matches(snapshot));
            Equal(false, new RoomProgressQuery(RoomProgressCoordinate.PlanStep, 1, 1).Matches(snapshot));
            Equal(62, snapshot.GetProgress(RoomProgressCoordinate.EnteredRoomCount));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void HubCannotAcquireInventedRoomProgress()
        {
            var hub = new RoomContext(new RoomId(Id(1)), new RoomTagSet(Array.Empty<RoomTagId>()), RoomPhase.None, 0);
            Equal(false, new RoomProgressQuery(RoomProgressCoordinate.StageRoomCount, 0, 0).Matches(new RoomFlowSnapshot(hub)));
            bool rejected = false;
            try { new RoomFlowSnapshot(hub, 1); } catch (ArgumentException) { rejected = true; }
            Equal(true, rejected);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TriggerDelayIntervalAndReplayKeepOneConsumptionPerEvent()
        {
            var counter = new RoomProgressTriggerCounter("run", 2, new RoomProgressTriggerState(1, 0, 0));
            Equal(false, counter.Observe("run", 1, true));
            Equal(false, counter.Observe("run", 1, true));
            Equal(false, counter.Observe("run", 2, true));
            Equal(true, counter.Observe("run", 3, true));
            var restored = new RoomProgressTriggerCounter("run", 2, counter.State);
            Equal(false, restored.Observe("run", 3, true));
            Equal(false, restored.Observe("run", 4, true));
            Equal(true, restored.Observe("run", 5, true));
            Equal(4, restored.State.Count);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TransitionAndForeignRunEventsCannotSpendDelayOrCount()
        {
            var counter = new RoomProgressTriggerCounter("run", 0, new RoomProgressTriggerState(1, 0, 0));
            Equal(false, counter.Observe("previous-run", 10, true));
            Equal(false, counter.Observe("run", 1, false));
            Equal(1, counter.State.DelayRemaining);
            Equal(false, counter.Observe("run", 2, true));
            Equal(true, counter.Observe("run", 3, true));
            Equal(1, counter.State.Count);
        }
    }
}
