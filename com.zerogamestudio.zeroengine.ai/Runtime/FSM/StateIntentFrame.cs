using System;
using System.Collections.Generic;

namespace ZeroEngine.FSM
{
    public enum StateIntentLayer { Base, Tactics, Emergency }
    public enum StateIntentDecision { Neutral, Selected, Held, Blocked, ConflictingOrder, Unauthorised, Consumed }
    public enum StateIntentSubmission { Accepted, Superseded, Duplicate, Conflict, Stale, Unauthorised, Closed }

    public readonly struct StateIntentStamp
    {
        public StateIntentStamp(int activation, int driver, long step)
        {
            Activation = activation;
            Driver = driver;
            Step = step;
        }

        public int Activation { get; }
        public int Driver { get; }
        public long Step { get; }

        internal bool Matches(in StateIntentStamp other) =>
            Activation == other.Activation && Driver == other.Driver && Step == other.Step;
    }

    public readonly struct StateIntentProposal<TValue>
    {
        public StateIntentProposal(StateIntentStamp stamp, int channel, StateIntentLayer layer, int priority,
            int authoredOrder, string source, TValue value)
        {
            Stamp = stamp;
            Channel = channel;
            Layer = layer;
            Priority = priority;
            AuthoredOrder = authoredOrder;
            Source = source;
            Value = value;
        }

        public StateIntentStamp Stamp { get; }
        public int Channel { get; }
        public StateIntentLayer Layer { get; }
        public int Priority { get; }
        public int AuthoredOrder { get; }
        public string Source { get; }
        public TValue Value { get; }
    }

    public readonly struct StateIntentValue<TValue>
    {
        internal StateIntentValue(bool hasValue, TValue value, string source, StateIntentDecision decision)
        {
            HasValue = hasValue;
            Value = value;
            Source = source;
            Decision = decision;
        }

        public bool HasValue { get; }
        public TValue Value { get; }
        public string Source { get; }
        public StateIntentDecision Decision { get; }
    }

    /// <summary>
    /// Compose per-channel intents once per host step. The host owns authority, constraints and edge consumption.
    /// A present value may explicitly request zero movement or a released button.
    /// </summary>
    public sealed class StateIntentFrame<TValue>
    {
        private struct Channel
        {
            public StateIntentProposal<TValue> Choice;
            public bool HasChoice;
            public bool ConflictingOrder;
            public bool Blocked;
            public StateIntentValue<TValue> Held;
            public StateIntentValue<TValue> Final;
            public bool Consumed;
        }

        private readonly Channel[] _channels;
        private StateIntentStamp _stamp;
        private bool _hasFrame;
        private bool _authority;
        private bool _sealed;

        public StateIntentFrame(int channelCount)
        {
            if (channelCount < 1) throw new ArgumentOutOfRangeException(nameof(channelCount));
            _channels = new Channel[channelCount];
        }

        public void Begin(StateIntentStamp stamp, bool hasAuthority)
        {
            if (_hasFrame && (stamp.Activation < _stamp.Activation ||
                (stamp.Activation == _stamp.Activation && stamp.Driver < _stamp.Driver)))
                throw new InvalidOperationException("An earlier activation or driver cannot replace this intent frame.");
            if (_hasFrame && stamp.Activation == _stamp.Activation && stamp.Step <= _stamp.Step)
                throw new InvalidOperationException("An activation can submit only one final intent per simulation step.");
            _stamp = stamp;
            _hasFrame = true;
            _sealed = false;
            _authority = hasAuthority;
            Array.Clear(_channels, 0, _channels.Length);
        }

        public StateIntentSubmission Submit(in StateIntentProposal<TValue> proposal)
        {
            if (!_hasFrame || _sealed) return StateIntentSubmission.Closed;
            if (!_stamp.Matches(proposal.Stamp)) return StateIntentSubmission.Stale;
            if (!_authority) return StateIntentSubmission.Unauthorised;
            if (proposal.Layer < StateIntentLayer.Base || proposal.Layer > StateIntentLayer.Emergency ||
                string.IsNullOrWhiteSpace(proposal.Source))
                throw new ArgumentException("A configured layer and stable source are required.", nameof(proposal));
            ref Channel channel = ref At(proposal.Channel);
            if (channel.HasChoice)
            {
                int rank = Compare(proposal, channel.Choice);
                if (rank > 0) return StateIntentSubmission.Superseded;
                if (rank == 0)
                {
                    if (!channel.ConflictingOrder && proposal.Source == channel.Choice.Source &&
                        EqualityComparer<TValue>.Default.Equals(proposal.Value, channel.Choice.Value))
                        return StateIntentSubmission.Duplicate;
                    channel.ConflictingOrder = true;
                    return StateIntentSubmission.Conflict;
                }
            }
            channel.Choice = proposal;
            channel.HasChoice = true;
            channel.ConflictingOrder = false;
            return StateIntentSubmission.Accepted;
        }

        /// <summary>Apply a mode, coordination or hard execution constraint.</summary>
        public void Block(int channel)
        {
            EnsureOpen();
            At(channel).Blocked = true;
        }

        /// <summary>Retain a valid current holder while its cancellation or switch is still undecided.</summary>
        public void Retain(int channel, TValue value, string source)
        {
            EnsureOpen();
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("A stable holder is required.", nameof(source));
            ref Channel slot = ref At(channel);
            if (slot.Held.HasValue) throw new InvalidOperationException("Only one active holder is allowed per channel.");
            slot.Held = new StateIntentValue<TValue>(true, value, source, StateIntentDecision.Held);
        }

        public void Seal()
        {
            EnsureOpen();
            for (int i = 0; i < _channels.Length; i++)
            {
                ref Channel channel = ref _channels[i];
                if (!_authority) channel.Final = Empty(StateIntentDecision.Unauthorised);
                else if (channel.Blocked) channel.Final = Empty(StateIntentDecision.Blocked);
                else if (channel.Held.HasValue) channel.Final = channel.Held;
                else if (channel.ConflictingOrder) channel.Final = Empty(StateIntentDecision.ConflictingOrder);
                else if (channel.HasChoice)
                    channel.Final = new StateIntentValue<TValue>(true, channel.Choice.Value, channel.Choice.Source, StateIntentDecision.Selected);
                else channel.Final = Empty(StateIntentDecision.Neutral);
            }
            _sealed = true;
        }

        public StateIntentValue<TValue> Read(int channel)
        {
            if (!_sealed) throw new InvalidOperationException("Seal the host step before reading the intent.");
            ref Channel slot = ref At(channel);
            return slot.Consumed ? Empty(StateIntentDecision.Consumed) : slot.Final;
        }

        /// <summary>Called by the host for an accepted or rejected edge attempt, according to its compatibility rules.</summary>
        public bool TryConsumeEdge(int channel, out StateIntentValue<TValue> intent)
        {
            intent = Read(channel);
            if (!intent.HasValue) return false;
            At(channel).Consumed = true;
            return true;
        }

        private static int Compare(in StateIntentProposal<TValue> proposed, in StateIntentProposal<TValue> current)
        {
            int rank = ((int)current.Layer).CompareTo((int)proposed.Layer);
            if (rank != 0) return rank;
            rank = proposed.Priority.CompareTo(current.Priority);
            return rank != 0 ? rank : proposed.AuthoredOrder.CompareTo(current.AuthoredOrder);
        }

        private static StateIntentValue<TValue> Empty(StateIntentDecision reason) => new(false, default, null, reason);

        private ref Channel At(int channel)
        {
            if ((uint)channel >= (uint)_channels.Length) throw new ArgumentOutOfRangeException(nameof(channel));
            return ref _channels[channel];
        }

        private void EnsureOpen()
        {
            if (!_hasFrame || _sealed) throw new InvalidOperationException("The current host step is not open for writes.");
        }
    }
}
