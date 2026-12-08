using System;
using System.Collections.Generic;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Recovery
{
    /// <summary>Tracks unanimous choices among the active members of one checkpoint step.</summary>
    public sealed class UnanimousChoiceGate<TPlayer>
    {
        private readonly Func<TPlayer, bool> validPlayer;
        private readonly int maximumPlayers;
        private readonly int maximumChoices;
        private readonly HashSet<TPlayer> requiredPlayers = new();
        private readonly Dictionary<TPlayer, int> choices = new();
        private readonly Dictionary<TPlayer, uint> lastIntentSequences = new();

        public UnanimousChoiceGate(Func<TPlayer, bool> validPlayer, int maximumPlayers, int maximumChoices)
        {
            this.validPlayer = validPlayer ?? throw new ArgumentNullException(nameof(validPlayer));
            if (maximumPlayers <= 0)
                throw new ArgumentOutOfRangeException(nameof(maximumPlayers));
            if (maximumChoices <= 0)
                throw new ArgumentOutOfRangeException(nameof(maximumChoices));
            this.maximumPlayers = maximumPlayers;
            this.maximumChoices = maximumChoices;
        }

        public ulong SourceCheckpointSequence { get; private set; }
        public int StepIndex { get; private set; } = -1;
        public uint Revision { get; private set; }
        public int RequiredCount => requiredPlayers.Count;

        public bool TryBeginStep(ulong sourceCheckpointSequence, int stepIndex, IReadOnlyList<TPlayer> activePlayers)
        {
            if (sourceCheckpointSequence == 0 || stepIndex < 0 || activePlayers == null ||
                activePlayers.Count < 1 || activePlayers.Count > maximumPlayers ||
                sourceCheckpointSequence < SourceCheckpointSequence ||
                sourceCheckpointSequence == SourceCheckpointSequence && stepIndex != StepIndex)
                return false;

            var nextPlayers = new HashSet<TPlayer>();
            foreach (TPlayer player in activePlayers)
            {
                if (!validPlayer(player) || !nextPlayers.Add(player))
                    return false;
            }

            if (sourceCheckpointSequence != SourceCheckpointSequence)
            {
                choices.Clear();
                lastIntentSequences.Clear();
                SourceCheckpointSequence = sourceCheckpointSequence;
                StepIndex = stepIndex;
                Revision = 0;
            }
            if (!requiredPlayers.SetEquals(nextPlayers))
            {
                var departed = new List<TPlayer>();
                foreach (TPlayer player in choices.Keys)
                {
                    if (!nextPlayers.Contains(player))
                        departed.Add(player);
                }
                foreach (TPlayer player in departed)
                    choices.Remove(player);

                // A returning player confirms again with a newer input sequence for the same step.
                requiredPlayers.Clear();
                requiredPlayers.UnionWith(nextPlayers);
                AdvanceRevision();
            }
            if (Revision == 0)
                AdvanceRevision();

            return true;
        }

        public bool TrySelect(ulong sourceCheckpointSequence, int stepIndex, TPlayer player,
            uint intentSequence, int choiceIndex, int choiceCount)
        {
            if (sourceCheckpointSequence != SourceCheckpointSequence || stepIndex != StepIndex ||
                !requiredPlayers.Contains(player) || intentSequence == 0 ||
                choiceCount < 1 || choiceCount > maximumChoices || choiceIndex < 0 || choiceIndex >= choiceCount)
                return false;

            if (lastIntentSequences.TryGetValue(player, out uint lastIntent) &&
                !MessageSequenceGate.IsNewer(intentSequence, lastIntent))
                return false;

            bool hadChoice = choices.TryGetValue(player, out int previousChoice);
            lastIntentSequences[player] = intentSequence;
            choices[player] = choiceIndex;
            if (!hadChoice || choiceIndex != previousChoice)
                AdvanceRevision();

            return true;
        }

        public int GetChoice(TPlayer player) => choices.TryGetValue(player, out int choice) ? choice : -1;

        public int CountForChoice(int choiceIndex)
        {
            int count = 0;
            foreach (int choice in choices.Values)
            {
                if (choice == choiceIndex)
                    count++;
            }
            return count;
        }

        public bool TryGetConsensus(out int choiceIndex)
        {
            choiceIndex = -1;
            if (requiredPlayers.Count == 0 || choices.Count != requiredPlayers.Count)
                return false;

            foreach (int choice in choices.Values)
            {
                if (choiceIndex < 0)
                    choiceIndex = choice;
                else if (choiceIndex != choice)
                {
                    choiceIndex = -1;
                    return false;
                }
            }
            return choiceIndex >= 0;
        }

        public void Reset()
        {
            choices.Clear();
            lastIntentSequences.Clear();
            requiredPlayers.Clear();
            SourceCheckpointSequence = 0;
            StepIndex = -1;
            Revision = 0;
        }

        private void AdvanceRevision() => Revision = Revision == uint.MaxValue ? 1u : Revision + 1u;
    }
}
