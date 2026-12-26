using System;

namespace ZeroEngine.Rooms
{
    public enum RoomProgressCoordinate { PlanStep = 0, StageRoomCount = 1, EnteredRoomCount = 2 }

    public sealed class RoomFlowSnapshot
    {
        public RoomContext Context { get; }
        public int StageRoomCount { get; }
        public int EnteredRoomCount { get; }

        public RoomFlowSnapshot(RoomContext context, int stageRoomCount = 0, int enteredRoomCount = 0)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            if (stageRoomCount < 0 || enteredRoomCount < 0) throw new ArgumentOutOfRangeException(nameof(stageRoomCount));
            if (!context.HasActiveMode && (stageRoomCount != 0 || enteredRoomCount != 0) ||
                stageRoomCount != 0 && !context.StageId.HasValue)
                throw new ArgumentException("Room counters require their owning mode/stage context.");
            StageRoomCount = stageRoomCount;
            EnteredRoomCount = enteredRoomCount;
        }

        public int GetProgress(RoomProgressCoordinate coordinate) => coordinate switch
        {
            RoomProgressCoordinate.PlanStep => Context.ProgressStep,
            RoomProgressCoordinate.StageRoomCount => StageRoomCount,
            RoomProgressCoordinate.EnteredRoomCount => EnteredRoomCount,
            _ => throw new ArgumentOutOfRangeException(nameof(coordinate))
        };
    }

    public sealed class RoomProgressQuery
    {
        public RoomProgressCoordinate Coordinate { get; }
        public int? Minimum { get; }
        public int? Maximum { get; }
        public RoomProgressQuery(RoomProgressCoordinate coordinate, int? minimum = null, int? maximum = null)
        {
            if (!Enum.IsDefined(typeof(RoomProgressCoordinate), coordinate) || minimum < 0 || maximum < 0 || minimum > maximum)
                throw new ArgumentException("Invalid room progress coordinate or range.");
            Coordinate = coordinate;
            Minimum = minimum;
            Maximum = maximum;
        }

        public bool Matches(RoomFlowSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (!Minimum.HasValue && !Maximum.HasValue) return true;
            if (Coordinate == RoomProgressCoordinate.PlanStep && !snapshot.Context.HasActiveRun ||
                Coordinate == RoomProgressCoordinate.StageRoomCount && !snapshot.Context.StageId.HasValue ||
                Coordinate == RoomProgressCoordinate.EnteredRoomCount && !snapshot.Context.HasActiveMode)
                return false;
            int value = snapshot.GetProgress(Coordinate);
            return (!Minimum.HasValue || value >= Minimum.Value) && (!Maximum.HasValue || value <= Maximum.Value);
        }
    }

    public readonly struct RoomProgressTriggerState
    {
        public int DelayRemaining { get; }
        public int Count { get; }
        public long LastEventOrdinal { get; }
        public RoomProgressTriggerState(int delayRemaining, int count, long lastEventOrdinal)
        {
            if (delayRemaining < 0 || count < 0 || lastEventOrdinal < 0) throw new ArgumentOutOfRangeException(nameof(count));
            DelayRemaining = delayRemaining;
            Count = count;
            LastEventOrdinal = lastEventOrdinal;
        }
    }

    // One ability instance subscribes to one event phase. Its ordinal belongs to the
    // existing flow/session save scope, which may include a mode's preparation area.
    public sealed class RoomProgressTriggerCounter
    {
        public string ScopeId { get; }
        public int Every { get; }
        public RoomProgressTriggerState State { get; private set; }
        public RoomProgressTriggerCounter(string scopeId, int every, RoomProgressTriggerState state)
        {
            if (string.IsNullOrWhiteSpace(scopeId) || every < 0) throw new ArgumentException("A progress-scope identity and nonnegative interval are required.");
            ScopeId = scopeId;
            Every = every;
            State = state;
        }

        public bool Observe(string scopeId, long eventOrdinal, bool countsAsProgress)
        {
            if (!StringComparer.Ordinal.Equals(ScopeId, scopeId) || eventOrdinal <= State.LastEventOrdinal || eventOrdinal <= 0) return false;
            if (!countsAsProgress)
            {
                State = new RoomProgressTriggerState(State.DelayRemaining, State.Count, eventOrdinal);
                return false;
            }
            if (State.DelayRemaining > 0)
            {
                State = new RoomProgressTriggerState(State.DelayRemaining - 1, State.Count, eventOrdinal);
                return false;
            }
            State = new RoomProgressTriggerState(0, checked(State.Count + 1), eventOrdinal);
            return Every == 0 || State.Count % Every == 0;
        }
    }
}
