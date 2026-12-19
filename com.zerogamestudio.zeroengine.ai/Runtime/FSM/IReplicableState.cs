using System;

namespace ZeroEngine.FSM
{
    /// <summary>
    /// Compact transport-neutral actor FSM state snapshot for replication and prediction reconciliation.
    /// </summary>
    [Serializable]
    public struct ActorStateSnapshot : IEquatable<ActorStateSnapshot>
    {
        public uint Epoch;
        public int StateIdHash;
        public float ElapsedSeconds;
        public int AnimationTagHash;
        public uint TransitionSequence;

        public bool IsValid => Epoch != 0u && float.IsFinite(ElapsedSeconds) && ElapsedSeconds >= 0f;

        public bool Equals(ActorStateSnapshot other) =>
            Epoch == other.Epoch &&
            StateIdHash == other.StateIdHash &&
            ElapsedSeconds.Equals(other.ElapsedSeconds) &&
            AnimationTagHash == other.AnimationTagHash &&
            TransitionSequence == other.TransitionSequence;

        public override bool Equals(object obj) => obj is ActorStateSnapshot other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Epoch, StateIdHash, AnimationTagHash, TransitionSequence);
    }

    /// <summary>
    /// Opt-in contract for states that project identity and elapsed timing across local or networked observers.
    /// </summary>
    public interface IReplicableState
    {
        int StableStateHash { get; }
        float StateElapsedSeconds { get; }
        int AnimationTagHash { get; }
    }

    /// <summary>
    /// Opt-in contract for owner-predicted states supporting deterministic snapshot capture and rollback restore.
    /// </summary>
    public interface IPredictableState<TSnapshot> : IReplicableState where TSnapshot : struct
    {
        TSnapshot CapturePredictionState();
        void RestorePredictionState(in TSnapshot snapshot);
    }
}
