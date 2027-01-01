#if ZE_MULTIPLAYER_HAS_NARRATIVE
using NUnit.Framework;
using ZeroEngine.Multiplayer.Narrative;
using ZeroEngine.Multiplayer.Session;

namespace ZeroEngine.Multiplayer.Tests.Narrative
{
    public sealed class MultiplayerNarrativeGateTests
    {
        [Test]
        public void NarrativeSessionPolicyGate_IsolatesSoloSavesAndFiltersRemoteBoundaries()
        {
            var scope = new SessionAuthorityScope();

            // Local solo mode allows mutations and solo-save persistence.
            NarrativePolicyDecision solo = NarrativeSessionPolicyGate.Evaluate(
                scope,
                NarrativeActionKind.MutateRelationship,
                NarrativeSessionPolicy.AllowedLocal);
            Assert.That(solo.Allowed, Is.True);
            Assert.That(solo.ShouldPersistToSoloSave, Is.True);

            // Remote actor boundary trigger is always blocked.
            NarrativePolicyDecision remoteBoundary = NarrativeSessionPolicyGate.Evaluate(
                scope,
                NarrativeActionKind.TriggerConversationBoundary,
                NarrativeSessionPolicy.AllowedLocal,
                isLocalActorTrigger: false);
            Assert.That(remoteBoundary.Allowed, Is.False);

            // In HostAuthoritative multiplayer: dialogue viewing allowed without solo-save writes;
            // relationship/history mutations never persist to solo save slots.
            scope.EnterHostAuthoritative(new SessionId("mp-1"), 1u);
            NarrativePolicyDecision hostView = NarrativeSessionPolicyGate.Evaluate(
                scope,
                NarrativeActionKind.ViewDialogue,
                NarrativeSessionPolicy.PerSeatReadOnly);
            Assert.That(hostView.Allowed, Is.True);
            Assert.That(hostView.ShouldPersistToSoloSave, Is.False);

            NarrativePolicyDecision hostRel = NarrativeSessionPolicyGate.Evaluate(
                scope,
                NarrativeActionKind.MutateRelationship,
                NarrativeSessionPolicy.AllowedLocal);
            Assert.That(hostRel.Allowed, Is.False);
            Assert.That(hostRel.ShouldPersistToSoloSave, Is.False);

            NarrativePolicyDecision hostAuthQuest = NarrativeSessionPolicyGate.Evaluate(
                scope,
                NarrativeActionKind.MutateQuestProgress,
                NarrativeSessionPolicy.HostAuthoritativeOnly);
            Assert.That(hostAuthQuest.Allowed, Is.True);
            Assert.That(hostAuthQuest.ShouldPersistToSoloSave, Is.False);

            // In GuestPending: all narrative actions fail closed before initial baseline.
            scope.ExitToLocalOwned();
            scope.EnterGuestPending(new SessionId("mp-1"), 1u);
            Assert.That(NarrativeSessionPolicyGate.Evaluate(scope, NarrativeActionKind.ViewDialogue, NarrativeSessionPolicy.AllowedLocal).Allowed, Is.False);
            Assert.That(NarrativeSessionPolicyGate.Evaluate(scope, NarrativeActionKind.AdvanceSharedDialogue, NarrativeSessionPolicy.AllowedLocal).Allowed, Is.False);

            // In GuestReadOnly: viewing dialogue is allowed, shared/quest mutations and AdvanceSharedDialogue are blocked.
            scope.PromoteGuestReadOnly(new SessionId("mp-1"), 1u);
            Assert.That(NarrativeSessionPolicyGate.Evaluate(scope, NarrativeActionKind.AdvanceSharedDialogue, NarrativeSessionPolicy.AllowedLocal).Allowed, Is.False);
            Assert.That(NarrativeSessionPolicyGate.Evaluate(scope, NarrativeActionKind.ViewDialogue, NarrativeSessionPolicy.HostAuthoritativeOnly).Allowed, Is.True);
            Assert.That(NarrativeSessionPolicyGate.Evaluate(scope, NarrativeActionKind.MutateQuestProgress, NarrativeSessionPolicy.HostAuthoritativeOnly).Allowed, Is.False);
            Assert.That(NarrativeSessionPolicyGate.Evaluate(scope, NarrativeActionKind.ViewDialogue, NarrativeSessionPolicy.BlockedInMultiplayer).Allowed, Is.False);

            // Unknown action enum fails closed even in local mode.
            Assert.That(NarrativeSessionPolicyGate.Evaluate(null, (NarrativeActionKind)99, NarrativeSessionPolicy.AllowedLocal).Allowed, Is.False);
        }
    }
}
#endif
