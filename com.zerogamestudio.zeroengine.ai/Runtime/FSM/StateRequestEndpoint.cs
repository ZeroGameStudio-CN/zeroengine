using System;

namespace ZeroEngine.FSM
{
    public enum StateRequestStatus
    {
        Unknown,
        Waiting,
        Entered,
        Succeeded,
        Failed,
        Rejected,
        Cancelled
    }

    public readonly struct StateRequestHandle : IEquatable<StateRequestHandle>
    {
        public StateRequestHandle(int activation, int driver, long sequence)
        {
            Activation = activation;
            Driver = driver;
            Sequence = sequence;
        }

        public int Activation { get; }
        public int Driver { get; }
        public long Sequence { get; }
        public bool IsValid => Sequence > 0;
        public bool Equals(StateRequestHandle other) =>
            Activation == other.Activation && Driver == other.Driver && Sequence == other.Sequence;
        public override bool Equals(object obj) => obj is StateRequestHandle other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Activation, Driver, Sequence);
    }

    public readonly struct StateRequestObservation
    {
        public StateRequestObservation(StateRequestHandle request, StateRequestStatus status, long executionId, string reason = null)
        {
            Request = request;
            Status = status;
            ExecutionId = executionId;
            Reason = reason;
        }

        public StateRequestHandle Request { get; }
        public StateRequestStatus Status { get; }
        public long ExecutionId { get; }
        public string Reason { get; }
    }

    /// <summary>The actor's authoritative request entry. A receipt identifies actual execution separately from acceptance.</summary>
    public interface IStateRequestEndpoint<TStateId>
    {
        StateRequestObservation Submit(TStateId target, object source);
        StateRequestObservation Observe(StateRequestHandle request);
        void Cancel(StateRequestHandle request, object source);
    }
}
