#if ZE_MULTIPLAYER_HAS_NARRATIVE
using System;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Narrative
{
    public enum NarrativeSessionPolicy : byte
    {
        AllowedLocal = 0,
        HostAuthoritativeOnly = 1,
        PerSeatReadOnly = 2,
        BlockedInMultiplayer = 3
    }

    public enum NarrativeActionKind : byte
    {
        ViewDialogue = 0,
        AdvanceSharedDialogue = 1,
        MutateRelationship = 2,
        MutateDialogueHistory = 3,
        MutateQuestProgress = 4,
        TriggerConversationBoundary = 5
    }

    public readonly struct NarrativePolicyDecision : IEquatable<NarrativePolicyDecision>
    {
        private NarrativePolicyDecision(bool allowed, bool shouldPersistToSoloSave, string reason)
        {
            Allowed = allowed;
            ShouldPersistToSoloSave = shouldPersistToSoloSave;
            Reason = reason ?? string.Empty;
        }

        public bool Allowed { get; }
        public bool ShouldPersistToSoloSave { get; }
        public string Reason { get; }

        public static NarrativePolicyDecision Allow(bool shouldPersistToSoloSave) =>
            new NarrativePolicyDecision(true, shouldPersistToSoloSave, string.Empty);

        public static NarrativePolicyDecision Block(string reason) =>
            new NarrativePolicyDecision(false, false, string.IsNullOrWhiteSpace(reason) ? "narrative.blocked" : reason);

        public bool Equals(NarrativePolicyDecision other) =>
            Allowed == other.Allowed &&
            ShouldPersistToSoloSave == other.ShouldPersistToSoloSave &&
            string.Equals(Reason, other.Reason, StringComparison.Ordinal);

        public override bool Equals(object obj) => obj is NarrativePolicyDecision other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Allowed.GetHashCode();
                hash = (hash * 397) ^ ShouldPersistToSoloSave.GetHashCode();
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(Reason ?? string.Empty);
                return hash;
            }
        }

        public static bool operator ==(NarrativePolicyDecision left, NarrativePolicyDecision right) => left.Equals(right);
        public static bool operator !=(NarrativePolicyDecision left, NarrativePolicyDecision right) => !left.Equals(right);
    }

    /// <summary>
    /// Session-aware policy gate for dialogue, conversation boundaries, NPC relationship
    /// mutations, and quest updates. Keeps solo narrative saves untouched during multiplayer
    /// sessions and prevents remote proxies from hijacking local conversation boundaries.
    /// </summary>
    public static class NarrativeSessionPolicyGate
    {
        public static NarrativePolicyDecision Evaluate(
            SessionAuthorityScope scope,
            NarrativeActionKind action,
            NarrativeSessionPolicy policy,
            bool isLocalActorTrigger = true)
        {
            if (action > NarrativeActionKind.TriggerConversationBoundary)
                return NarrativePolicyDecision.Block("narrative.unknown_action");

            if (action == NarrativeActionKind.TriggerConversationBoundary && !isLocalActorTrigger)
                return NarrativePolicyDecision.Block("narrative.remote_actor_boundary_filtered");

            if (scope == null || !scope.IsMultiplayerActive)
                return NarrativePolicyDecision.Allow(shouldPersistToSoloSave: true);

            if (scope.IsGuestPending)
                return NarrativePolicyDecision.Block("narrative.guest_pending_baseline");

            if (policy == NarrativeSessionPolicy.BlockedInMultiplayer)
                return NarrativePolicyDecision.Block("narrative.blocked_in_multiplayer");

            return EvaluateMultiplayerPolicy(scope, action, policy);
        }

        private static bool IsSaveMutation(NarrativeActionKind action) =>
            action == NarrativeActionKind.MutateRelationship ||
            action == NarrativeActionKind.MutateDialogueHistory ||
            action == NarrativeActionKind.MutateQuestProgress;

        private static NarrativePolicyDecision EvaluateMultiplayerPolicy(
            SessionAuthorityScope scope,
            NarrativeActionKind action,
            NarrativeSessionPolicy policy)
        {
            bool isMutation = IsSaveMutation(action);
            switch (policy)
            {
                case NarrativeSessionPolicy.AllowedLocal:
                    if (isMutation)
                        return NarrativePolicyDecision.Block("narrative.solo_save_mutation_isolated");
                    if (action == NarrativeActionKind.AdvanceSharedDialogue && scope.IsGuest)
                        return NarrativePolicyDecision.Block("narrative.guest_cannot_advance_shared_dialogue");
                    return NarrativePolicyDecision.Allow(shouldPersistToSoloSave: false);

                case NarrativeSessionPolicy.PerSeatReadOnly:
                    if (isMutation || action == NarrativeActionKind.AdvanceSharedDialogue)
                        return NarrativePolicyDecision.Block("narrative.per_seat_read_only");
                    return NarrativePolicyDecision.Allow(shouldPersistToSoloSave: false);

                case NarrativeSessionPolicy.HostAuthoritativeOnly:
                    if (!scope.IsHostAuthoritative)
                    {
                        if (action == NarrativeActionKind.ViewDialogue ||
                            action == NarrativeActionKind.TriggerConversationBoundary)
                        {
                            return NarrativePolicyDecision.Allow(shouldPersistToSoloSave: false);
                        }
                        return NarrativePolicyDecision.Block("narrative.host_authoritative_required");
                    }
                    // Even on host, multiplayer narrative state must never overwrite solo save slots.
                    return NarrativePolicyDecision.Allow(shouldPersistToSoloSave: false);

                default:
                    return NarrativePolicyDecision.Block("narrative.unknown_policy");
            }
        }
    }
}
#endif
