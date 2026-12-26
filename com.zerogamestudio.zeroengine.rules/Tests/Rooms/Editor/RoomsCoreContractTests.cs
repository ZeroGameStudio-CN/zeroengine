using System;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    // Permanent contracts: authoring identities, TCE selectors, run retirement and shared budgets.
    public sealed class RoomsCoreContractTests
    {
        private static string Id(int value) => value.ToString("x32");
        private static RoomTagId Tag(int value) => new RoomTagId(Id(value));
        private static RoomId Room(int value) => new RoomId(Id(value));
        private static GameModeId Mode(int value) => new GameModeId(Id(value));
        private static BudgetGroupId Group(int value) => new BudgetGroupId(Id(value));
        private static RunGenerationIdentity Identity(string content = "content-a", string binding = "binding-a") =>
            new RunGenerationIdentity(Mode(10), new GenerationProfileId(Id(11)), "policy-1", content, "rules-1", binding);
        private static RoomOpportunity Opportunity(int id, int cycle = 0, bool optional = false,
            OpportunityState state = OpportunityState.Reserved) =>
            new RoomOpportunity(Id(id), new PlacementRuleId(Id(30)), Group(20), Room(1), cycle,
                cycle * 10 + 3, optional, state);
        private static RoomOpportunityLedger Ledger(int guaranteed = 1, int optional = 0,
            BudgetScope groupScope = BudgetScope.Cycle, int groupMaximum = 4) =>
            new RoomOpportunityLedger("run-1", new SpecialRoomBudget(guaranteed, optional, BudgetScope.Cycle),
                new[] { new BudgetGroupLimit(Group(20), groupMaximum, groupScope) });

#if UNITY_EDITOR
        [Test]
#endif
        public void StableIdsRejectMissingAndNormalizeCase()
        {
            Throws<ArgumentException>(() => new RoomId(string.Empty));
            Throws<ArgumentException>(() => new RoomId(new string('0', 32)));
            Throws<ArgumentException>(() => new RoomId("abcdefabcdefabcdefabcdefabcdefag"));
            Equal(new RoomId("abcdefabcdefabcdefabcdefabcdefab"), new RoomId("ABCDEFABCDEFABCDEFABCDEFABCDEFAB"));
            Check(!default(RoomId).IsValid, "Unassigned identities must stay invalid.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void TagsSupportAllAnyNoneAndDoNotDuplicate()
        {
            var tags = new RoomTagSet(new[] { Tag(2), Tag(1), Tag(2) });
            Equal(2, tags.Ids.Count);
            Check(new RoomTagQuery(new[] { Tag(1) }, new[] { Tag(2), Tag(3) }, new[] { Tag(4) }).Matches(tags), "Expected match.");
            Check(!new RoomTagQuery(any: new[] { Tag(3) }).Matches(tags), "Any must match at least one tag.");
            Check(!new RoomTagQuery(none: new[] { Tag(2) }).Matches(tags), "Excluded tags must reject.");
            Check(RoomTagQuery.Unrestricted.Matches(tags), "An explicit empty tag filter is unrestricted.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void InvalidTagsAndContradictoryQueriesNeverBecomeUnrestricted()
        {
            Throws<ArgumentException>(() => new RoomTagQuery(any: new[] { default(RoomTagId) }));
            Throws<ArgumentException>(() => new RoomTagQuery(all: new[] { Tag(1) }, none: new[] { Tag(1) }));
            Throws<ArgumentException>(() => new RoomContextQuery(Array.Empty<RoomContextClause>()));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ContextAlternativesSeparateShopTagsFromTradingPhase()
        {
            var query = new RoomContextQuery(new[]
            {
                new RoomContextClause(new RoomTagQuery(any: new[] { Tag(2) })),
                new RoomContextClause(modes: new[] { Mode(10) }, phases: new[] { RoomPhase.Trading })
            });
            var combatTags = new RoomTagSet(new[] { Tag(1) });
            var combat = new RoomContext(Room(1), combatTags, RoomPhase.Combat, 1, "run", Mode(10));
            var trading = new RoomContext(Room(1), combatTags, RoomPhase.Trading, 1, "run", Mode(10));
            var shop = new RoomContext(Room(2), new RoomTagSet(new[] { Tag(2) }), RoomPhase.Trading, 2, "run", Mode(11));
            Check(!query.Matches(combat), "A combat room must not acquire the shop classification.");
            Check(query.Matches(trading) && query.Matches(shop), "Both explicit alternatives must match.");
            Equal(1, combatTags.Ids.Count);
            Check(!combatTags.Contains(Tag(2)), "Phase changes cannot mutate static tags.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void HubHasNoInventedRunAndProgressFiltersExcludeIt()
        {
            var hub = new RoomContext(Room(1), new RoomTagSet(Array.Empty<RoomTagId>()), RoomPhase.None, 1);
            Check(!hub.HasActiveRun, "The hub has no run mode.");
            Check(!new RoomContextClause(minProgressStep: 0).Matches(hub), "Run progress cannot match the hub.");
            Check(new RoomContextClause(activeRun: ActiveRunRequirement.NoActiveRun).Matches(hub), "Explicit hub selector.");
            Throws<ArgumentException>(() => new RoomContextClause(minProgressStep: 3, maxProgressStep: 2));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ResumeRequiresIdenticalGameplayAndResourceIdentity()
        {
            Equal(RunResumeAction.ContinueCommittedPlan,
                RunResumePolicy.Evaluate(SavedRunFormat.Current, Identity(), Identity(), true, true).Action);
            Equal(RunResumeReason.ContentMismatch,
                RunResumePolicy.Evaluate(SavedRunFormat.Current, Identity(), Identity("content-b"), true, true).Reason);
            Equal(RunResumeAction.PrepareReturnToHub,
                RunResumePolicy.Evaluate(SavedRunFormat.Current, Identity(), Identity(binding: "binding-b"), true, true).Action);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RetiredRunsReturnToHubOnlyWithValidatedPermanentProgress()
        {
            Equal(RunResumeAction.PrepareReturnToHub,
                RunResumePolicy.Evaluate(SavedRunFormat.RecognizedRetiredFormat, null, Identity(), false, true).Action);
            Equal(RunResumeAction.PreserveAndReturnToMenu,
                RunResumePolicy.Evaluate(SavedRunFormat.RecognizedRetiredFormat, null, Identity(), false, false).Action);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CorruptAndFutureRunsAreNeverSilentlyRetired()
        {
            Equal(RunResumeAction.PreserveAndReturnToMenu,
                RunResumePolicy.Evaluate(SavedRunFormat.Corrupt, null, Identity(), false, true).Action);
            Equal(RunResumeAction.PreserveAndReturnToMenu,
                RunResumePolicy.Evaluate(SavedRunFormat.UnknownOrFuture, null, Identity(), false, true).Action);
            Equal(RunResumeReason.InvalidRunState,
                RunResumePolicy.Evaluate(SavedRunFormat.Current, Identity(), Identity(), false, true).Reason);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OfferedAndDeclinedOpportunitiesDoNotRefundBudget()
        {
            var ledger = Ledger();
            Check(ledger.TryReserve(Opportunity(101), out _), "Initial reservation.");
            Equal(OpportunityTransitionResult.Applied, ledger.Publish(Id(101)));
            Equal(OpportunityTransitionResult.Applied, ledger.Decline(Id(101)));
            Equal(OpportunityTransitionResult.AlreadyApplied, ledger.Publish(Id(101)));
            Equal(OpportunityTransitionResult.Rejected, ledger.Expire(Id(101)));
            Check(!ledger.TryReserve(Opportunity(102), out _), "Declining an offered room cannot create another opportunity.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OnlyUnpublishedReservationCanExpire()
        {
            var ledger = Ledger();
            Check(ledger.TryReserve(Opportunity(101), out _), "Initial reservation.");
            Equal(OpportunityTransitionResult.Applied, ledger.Expire(Id(101)));
            Equal(OpportunityTransitionResult.AlreadyApplied, ledger.Expire(Id(101)));
            Check(!ledger.TryReserve(Opportunity(101), out _), "An expired identity cannot be recycled.");
            Check(ledger.TryReserve(Opportunity(102), out _), "Unpublished expiry releases its budget.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void OpportunityBindingCannotBeChangedByDuplicateMessages()
        {
            var ledger = Ledger();
            RoomOpportunity original = Opportunity(101);
            Check(ledger.TryReserve(original, out _), "Initial reservation.");
            Check(ledger.TryReserve(original, out _), "Same request is idempotent.");
            var different = new RoomOpportunity(original.Id, original.RuleId, original.GroupId, Room(2), 0, 3, false);
            Check(!ledger.TryReserve(different, out _), "A stable opportunity cannot change its target.");
            Equal(Room(1), ledger.Snapshot().Single().RoomId);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void RunQuotaSurvivesCycleBoundary()
        {
            var ledger = Ledger(groupScope: BudgetScope.Run, groupMaximum: 1);
            Check(ledger.TryReserve(Opportunity(101), out _), "Cycle zero reservation.");
            ledger.Publish(Id(101));
            ledger.Enter(Id(101));
            Check(!ledger.TryReserve(Opportunity(102, cycle: 1), out _), "A new cycle cannot reset a run-scoped group limit.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void LedgerRestorePreservesConsumptionAndRejectsExcess()
        {
            var budget = new SpecialRoomBudget(1, 0, BudgetScope.Cycle);
            var groups = new[] { new BudgetGroupLimit(Group(20), 4, BudgetScope.Cycle) };
            var restored = RoomOpportunityLedger.Restore("run", budget, groups,
                new[] { Opportunity(101, state: OpportunityState.Declined) });
            Check(!restored.TryReserve(Opportunity(102), out _), "Restore cannot refund a published choice.");
            Throws<ArgumentException>(() => RoomOpportunityLedger.Restore("run", budget, groups,
                new[] { Opportunity(101), Opportunity(102) }));
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
        private static void Equal<T>(T expected, T actual)
        {
            if (!Equals(expected, actual)) throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }
        private static void Throws<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
        }
    }
}
