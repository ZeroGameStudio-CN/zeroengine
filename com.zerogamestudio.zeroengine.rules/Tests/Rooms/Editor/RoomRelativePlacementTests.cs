using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_EDITOR
using NUnit.Framework;
#endif

namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomRelativePlacementTests
    {
        private static string Id(int n) => n.ToString("x32");
        private static RoomId Room(int n) => new RoomId(Id(n));
        private static PlacementRuleId Rule(int n) => new PlacementRuleId(Id(n));
        private static readonly StageId Stage = new StageId(Id(100));
        private static readonly BudgetGroupId Group = new BudgetGroupId(Id(200));
        private static RoomPlacementSelector Select(int room) => new RoomPlacementSelector(new[] { Room(room) });
        private static RoomRelativePlacementRule Between(bool sameStage = false, int tolerance = 0) =>
            new RoomRelativePlacementRule(Id(300), Select(2), new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3)),
                new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3)), toleranceSteps: tolerance, sameStage: sameStage, displayName: "Boss interval midpoint");
        private static RoomRelativePlacementRule Counted(PlacementRuleId ruleId, RoomCountRange count)
        {
            var anchor = new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3));
            return new RoomRelativePlacementRule(Id(303),
                new RoomPlacementSelector(new[] { Room(2), Room(4) }, new[] { ruleId }, restrictRules: true),
                anchor, anchor, countPerInterval: count);
        }

        private static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException(message); }
        private static RoomPlacementDemand Demand(int id, int room, IEnumerable<int> steps, bool special = false, bool conditional = false, StageId? stage = null) =>
            new RoomPlacementDemand(Id(id), Rule(id), steps.Select(step => new RoomPlacementOption(step, 0, stage ?? Stage, Room(room))),
                special ? Group : (BudgetGroupId?)null, conditional);
        private static RoomPlanningProfile Profile(bool cyclic = false, IEnumerable<RoomRelativePlacementRule> relative = null)
        {
            int length = cyclic ? 10 : 21;
            var rules = new List<RoomPlanningRule>();
            foreach (int step in cyclic ? new[] { 1 } : new[] { 1, 11, 21 })
                rules.Add(new RoomPlanningRule(Rule(1000 + step), null, false, true, step, step, 1, 1, new[] { new RoomCandidate(Room(3)) }));
            int count = cyclic ? 1 : 2;
            rules.Add(new RoomPlanningRule(Rule(1200), Group, false, false, 1, length, count, count, new[] { new RoomCandidate(Room(2), 7) }));
            return new RoomPlanningProfile(new GenerationProfileId(Id(500)), new SpecialRoomBudget(count, 0, cyclic ? BudgetScope.Cycle : BudgetScope.Run),
                new[] { new RoomPlanningStage(Stage, length, 1, new[] { new RoomCandidate(Room(1)) }, 0, count) }, rules,
                Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, count, cyclic ? BudgetScope.Cycle : BudgetScope.Run) },
                new Dictionary<BudgetGroupId, int>(), searchLimit: 100000, relativeRules: relative ?? new[] { Between() });
        }
        private static RoomPlanCycle Cycle(RoomPlanningProfile profile, RoomPlanResult result, int index = 0) =>
            new RoomPlanCycle(index, profile.CycleLength, result.Placements.Select(p => new RoomDoorPlan(p, "", "")));

#if UNITY_EDITOR
        [Test]
#endif
        public void OneRuleFindsAllAdjacentBossIntervalsWithoutChangingCountsOrWeights()
        {
            var profile = Profile();
            for (uint seed = 0; seed < 12; seed++)
            {
                var result = RoomProfilePlanner.Solve(profile, seed);
                Require(result.Outcome == RoomPlanOutcome.Success, result.Diagnostic);
                Require(result.Placements.Where(p => p.RoomId == Room(2)).Select(p => p.GlobalStep).OrderBy(n => n).SequenceEqual(new[] { 6, 16 }), "All adjacent intervals must use their own midpoint.");
                Require(result.Placements.Count(p => p.IsSpecial) == 2, "The relative rule changed the special count.");
                Require(profile.Rules.Single(r => r.Id == Rule(1200)).Rooms.Single().Weight == 7, "The relative rule changed a candidate weight.");
                new RoomCommittedCycleAudit().Check(profile, Cycle(profile, result));
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PerIntervalCountReusesThePoolAcrossAllPairs()
        {
            var original = Profile();
            var originalRule = original.Rules.Single(rule => rule.GroupId.HasValue);
            var anchors = original.Rules.Where(rule => !rule.GroupId.HasValue);
            var target = new RoomPlanningRule(originalRule.Id, Group, false, false, 1, 21, 1, 1,
                new[] { new RoomCandidate(Room(2), 7), new RoomCandidate(Room(4), 3) });
            var profile = new RoomPlanningProfile(original.Id, original.Budget, original.Stages, anchors.Append(target),
                new[] { new RoomReuseLimit(Room(2), maximumPerCycle: 1), new RoomReuseLimit(Room(4), maximumPerCycle: 1) },
                original.GroupLimits, original.GroupDistances,
                relativeRules: new[] { Counted(target.Id, RoomCountRange.Exact(1)) });
            var result = RoomProfilePlanner.Solve(profile, 17);
            Require(result.Outcome == RoomPlanOutcome.Success, result.Diagnostic);
            var rooms = result.Placements.Where(placement => placement.RuleId == target.Id).ToArray();
            Require(rooms.Select(placement => placement.GlobalStep).SequenceEqual(new[] { 6, 16 }),
                "The per-interval count was interpreted as a flow total.");
            Require(rooms.Select(placement => placement.RoomId).Distinct().Count() == 2,
                "The authored room reuse limit was bypassed.");
            new RoomCommittedCycleAudit().Check(profile, Cycle(profile, result));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CountedMidpointsShareIndependentQuotasAndLeaveExtraRoomsOutsideTheMidpoint()
        {
            var baseline = Profile(relative: Array.Empty<RoomRelativePlacementRule>());
            var lab = new RoomPlanningRule(Rule(1201), Group, false, false, 1, 21, 1, 2, new[] { new RoomCandidate(Room(2), 7) });
            var gift = new RoomPlanningRule(Rule(1202), Group, false, false, 1, 21, 1, 1, new[] { new RoomCandidate(Room(4), 3) });
            var anchor = new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3));
            var rule = new RoomRelativePlacementRule(Id(304), new RoomPlacementSelector(new[] { Room(2), Room(4) },
                special: true, conditional: false), anchor, anchor, countPerInterval: RoomCountRange.Exact(1), countWindowOnly: true);
            var profile = new RoomPlanningProfile(baseline.Id, new SpecialRoomBudget(3, 0, BudgetScope.Run),
                new[] { new RoomPlanningStage(Stage, 21, 1, new[] { new RoomCandidate(Room(1)) }, 0, 3) },
                baseline.Rules.Where(value => !value.GroupId.HasValue).Concat(new[] { lab, gift }), Array.Empty<RoomReuseLimit>(),
                new[] { new BudgetGroupLimit(Group, 3, BudgetScope.Run) }, baseline.GroupDistances, relativeRules: new[] { rule });

            Require(profile.Rules.Single(value => value.Id == lab.Id).Count == new RoomCountRange(1, 2), "The interval rewrote Lab's original count.");
            Require(profile.Rules.Single(value => value.Id == gift.Id).Rooms.Single().Weight == 3, "The interval rewrote a candidate weight.");
            var plan = RoomProfilePlanner.Solve(profile, 17);
            Require(plan.Outcome == RoomPlanOutcome.Success, plan.Diagnostic);
            var specials = plan.Placements.Where(placement => placement.IsSpecial).ToArray();
            Require(specials.Count(placement => placement.RuleId == lab.Id) == 2 &&
                    specials.Count(placement => placement.RuleId == gift.Id) == 1, "A placement lost its original quota owner.");
            Require(specials.Count(placement => placement.GlobalStep == 6) == 1 &&
                    specials.Count(placement => placement.GlobalStep == 16) == 1 &&
                    specials.Count(placement => placement.GlobalStep != 6 && placement.GlobalStep != 16) == 1,
                "Expected two filled midpoints and one extra special room elsewhere.");
            new RoomCommittedCycleAudit().Check(profile, Cycle(profile, plan));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CountedMidpointsFailWhenOnlyOneGuaranteedOpportunityCanCoverTwoMidpoints()
        {
            var anchor = new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3));
            var rule = new RoomRelativePlacementRule(Id(304), new RoomPlacementSelector(new[] { Room(2), Room(4) },
                special: true, conditional: false), anchor, anchor, countPerInterval: RoomCountRange.Exact(1), countWindowOnly: true);
            var demands = new[]
            {
                Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }), Demand(3, 3, new[] { 21 }),
                Demand(20, 2, new[] { 6, 16 }, special: true), Demand(21, 4, new[] { 16 }, special: true, conditional: true)
            };
            var plan = RoomPlanner.Solve(new RoomPlanProblem(0, 0, 21, demands, relativeRules: new[] { rule }));
            Require(plan.Outcome == RoomPlanOutcome.Infeasible && plan.Diagnostic.Contains("only 1 eligible opportunities"), plan.Diagnostic);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PerIntervalCountRejectsAnUnfilledPairEvenWhenTheTotalMatches()
        {
            var target = Rule(20);
            var anchors = new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }), Demand(3, 3, new[] { 21 }) };
            var first = new RoomPlacementDemand(Id(21), target, new[] { new RoomPlacementOption(6, 0, Stage, Room(2)) }, Group);
            var second = new RoomPlacementDemand(Id(22), target, new[] { new RoomPlacementOption(6, 1, Stage, Room(4)) }, Group);
            var unscoped = RoomPlanner.Solve(new RoomPlanProblem(0, 0, 21, anchors.Concat(new[] { first, second })));
            Require(unscoped.Outcome == RoomPlanOutcome.Success, unscoped.Diagnostic);
            var perInterval = new RoomPlanProblem(0, 0, 21, anchors.Concat(new[] { first, second }),
                relativeRules: new[] { Counted(target, RoomCountRange.Exact(1)) });
            var result = RoomPlanner.Solve(perInterval);
            Require(result.Outcome == RoomPlanOutcome.Infeasible && result.Diagnostic.Contains("11–21"), result.Diagnostic);
            Require(!new RoomRelativePlacementCheck(perInterval).Validate(unscoped.Placements, out _),
                "Committed validation accepted two entrances in one interval and none in the other.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void DynamicAnchorChoicesAreValidatedAfterTheirPositionsBecomeKnown()
        {
            var demands = new[] { Demand(1, 3, new[] { 1, 3 }), Demand(2, 3, new[] { 11, 13 }), Demand(3, 2, Enumerable.Range(2, 11), true) };
            for (uint seed = 0; seed < 8; seed++)
            {
                var problem = new RoomPlanProblem(seed, 0, 13, demands, relativeRules: new[] { Between() });
                var result = RoomPlanner.Solve(problem);
                Require(result.Outcome == RoomPlanOutcome.Success, result.Diagnostic);
                int first = result.Placements.Where(p => p.RoomId == Room(3)).Min(p => p.GlobalStep);
                int last = result.Placements.Where(p => p.RoomId == Room(3)).Max(p => p.GlobalStep);
                Require(result.Placements.Single(p => p.RoomId == Room(2)).GlobalStep == first + 1 + (last - first - 1) / 2, "Dynamic midpoint differs.");
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void InfeasibleWindowsFailWithoutDroppingTheSpecialOpportunity()
        {
            var problem = new RoomPlanProblem(9, 0, 11, new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }), Demand(3, 2, new[] { 2 }, true) },
                relativeRules: new[] { Between() });
            var result = RoomPlanner.Solve(problem);
            Require(result.Outcome == RoomPlanOutcome.Infeasible, "An impossible position must not be silently ignored.");
            Require(result.Diagnostic.Contains("Boss interval midpoint"), "Failure should identify the conflicting relative rule.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void ConditionalReservationsObeyTheSamePositionWindow()
        {
            var problem = new RoomPlanProblem(1, 0, 11, new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }),
                Demand(3, 2, new[] { 2, 6, 10 }, true, true), Demand(4, 1, new[] { 6 }) }, relativeRules: new[] { Between() });
            var result = RoomPlanner.Solve(problem);
            Require(result.Outcome == RoomPlanOutcome.Success, result.Diagnostic);
            Require(result.Placements.Single(p => p.Optional).GlobalStep == 6 && result.Placements.Any(p => !p.Optional && p.GlobalStep == 6), "A conditional reservation must keep its base fallback and position.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void DifferentRoomCandidatesAtOnePositionRemainSearchable()
        {
            var options = new[] { new RoomPlacementOption(2, 0, Stage, Room(2)), new RoomPlacementOption(2, 0, Stage, Room(1)) };
            var flexible = new RoomPlacementDemand(Id(4), Rule(4), options);
            var problem = new RoomPlanProblem(1, 0, 11, new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }), flexible },
                relativeRules: new[] { Between() });
            var result = RoomPlanner.Solve(problem);
            Require(result.Outcome == RoomPlanOutcome.Success && result.Placements.Single(p => p.OpportunityId == Id(4)).RoomId == Room(1), "Candidate pruning discarded an identity-sensitive alternative.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void StageBoundariesSupportRelativeWindowsWithoutAnyBossRoom()
        {
            var demands = Enumerable.Range(1, 9).Select(step => Demand(10 + step, step == 5 ? 2 : 1, new[] { step })).ToArray();
            var rule = new RoomRelativePlacementRule(Id(301), Select(2), new RoomRelativeAnchor(RoomRelativeAnchorKind.StageStart), new RoomRelativeAnchor(RoomRelativeAnchorKind.StageEnd));
            var result = RoomPlanner.Solve(new RoomPlanProblem(0, 0, 9, demands, relativeRules: new[] { rule }));
            Require(result.Outcome == RoomPlanOutcome.Success, result.Diagnostic);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void NearestStageBoundariesPairWithTheirOwnEndInLaterChapters()
        {
            var second = new StageId(Id(101));
            var rule = new RoomRelativePlacementRule(Id(301), Select(2),
                new RoomRelativeAnchor(RoomRelativeAnchorKind.StageStart), new RoomRelativeAnchor(RoomRelativeAnchorKind.StageEnd));
            foreach (int target in new[] { 5, 14, 13 })
            {
                var demands = Enumerable.Range(1, 18).Select(step => Demand(10 + step,
                    step == target ? 2 : 1, new[] { step }, stage: step <= 9 ? Stage : second)).ToArray();
                var problem = new RoomPlanProblem(0, 0, 18, demands, relativeRules: new[] { rule });
                var result = RoomPlanner.Solve(problem);
                var expected = target == 13 ? RoomPlanOutcome.Infeasible : RoomPlanOutcome.Success;
                Require(result.Outcome == expected, $"Step {target}: {result.Diagnostic}");
                var frozen = demands.Select(d => new RoomPlacement(d, d.Options[0]));
                bool valid = new RoomRelativePlacementCheck(problem).Validate(frozen, out var reason);
                Require(valid == (expected == RoomPlanOutcome.Success), $"Step {target}: {reason}");
            }
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void SameStageOptionControlsPairsAcrossChapterBoundaries()
        {
            var other = new StageId(Id(101));
            var demands = new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }, stage: other), Demand(3, 2, new[] { 6 }, true) };
            Require(RoomPlanner.Solve(new RoomPlanProblem(0, 0, 11, demands, relativeRules: new[] { Between() })).Outcome == RoomPlanOutcome.Success, "Cross-chapter pair should be available.");
            Require(RoomPlanner.Solve(new RoomPlanProblem(0, 0, 11, demands, relativeRules: new[] { Between(true) })).Outcome == RoomPlanOutcome.Infeasible, "A same-chapter rule crossed chapters.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CountedEndlessRouteUsesARealOpeningThenKeepsItsPeriodicSeams()
        {
            var targetId = Rule(1200);
            var rules = new[] {
                new RoomPlanningRule(Rule(1016), null, false, true, 16, 16, 1, 1, new[] { new RoomCandidate(Room(3)) }),
                new RoomPlanningRule(Rule(1020), null, false, true, 20, 20, 1, 1, new[] { new RoomCandidate(Room(3)) }),
                new RoomPlanningRule(targetId, Group, false, false, 1, 20, 1, 1, new[] { new RoomCandidate(Room(2)) })
            };
            var quota = RoomCountRange.UpTo(2);
            var profile = new RoomPlanningProfile(new GenerationProfileId(Id(500)),
                new SpecialRoomBudget(quota, RoomCountRange.Exact(0), BudgetScope.Cycle),
                new[] { new RoomPlanningStage(Stage, 20, 1, new[] { new RoomCandidate(Room(1)) }, 0, 2) }, rules,
                Array.Empty<RoomReuseLimit>(), new[] { new BudgetGroupLimit(Group, quota, BudgetScope.Cycle) },
                new Dictionary<BudgetGroupId, int>(), relativeRules: new[] { Counted(targetId, RoomCountRange.Exact(1)) });
            const string fingerprint = "counted-opening";
            var witness = RoomCycleContinuation.Prove(profile, fingerprint, 2);
            var history = new Dictionary<BudgetGroupId, int>();
            var opening = RoomCycleContinuation.Freeze(profile, 7, 0, witness, fingerprint, Array.Empty<RoomPlacement>(), history);
            Require(opening.Outcome == RoomPlanOutcome.Success, opening.Diagnostic);
            Require(opening.Placements.Where(p => p.RuleId == targetId).Select(p => p.GlobalStep).SequenceEqual(new[] { 18 }),
                "The opening reserved a room for a non-existent earlier anchor.");
            var next = RoomCycleContinuation.Freeze(profile, 7, 1, witness, fingerprint, opening.Placements, history);
            Require(next.Outcome == RoomPlanOutcome.Success, next.Diagnostic);
            Require(next.Placements.Where(p => p.RuleId == targetId).Select(p => p.GlobalStep).SequenceEqual(new[] { 28, 38 }),
                "A real cross-cycle interval or its in-cycle successor was lost.");
            var audit = new RoomCommittedCycleAudit();
            var future = witness.BoundaryAfter(1, fingerprint);
            audit.Check(profile, Cycle(profile, opening), next.Placements.Concat(future));
            audit.Check(profile, Cycle(profile, next, 1), opening.Placements.Concat(future));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void CountedAnchorChangesMustPreserveThePastAndReservedMidpoints()
        {
            var targetId = Rule(20);
            RoomPlacement Place(RoomPlacementDemand demand) => new RoomPlacement(demand, demand.Options[0]);
            RoomPlacement Target(int id, int step)
            {
                var option = new RoomPlacementOption(step, 0, Stage, Room(2));
                return Place(new RoomPlacementDemand(Id(id), targetId, new[] { option }, Group));
            }

            var relative = Counted(targetId, RoomCountRange.Exact(1));
            var future = new[] { Target(30, 28), Place(Demand(31, 3, new[] { 36 })) };
            var opening = RoomPlanner.Solve(new RoomPlanProblem(0, 0, 20, new[] { Demand(32, 3, new[] { 18, 20 }) },
                boundaryPlacements: future, relativeRules: new[] { relative }, relativeRepeats: true));
            Require(opening.Outcome == RoomPlanOutcome.Success && opening.Placements.Single().GlobalStep == 20, opening.Diagnostic);

            var past = new[] { Place(Demand(33, 3, new[] { 10 })), Target(34, 16) };
            var next = RoomPlanner.Solve(new RoomPlanProblem(0, 1, 20, new[] { Demand(35, 3, new[] { 22, 26 }) },
                boundaryPlacements: past, relativeRules: new[] { relative }, relativeRepeats: true));
            Require(next.Outcome == RoomPlanOutcome.Success && next.Placements.Single().GlobalStep == 22, next.Diagnostic);
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void EndlessProofAndFollowingCycleKeepRelativeRulesAtTheSeam()
        {
            var profile = Profile(true);
            var witness = RoomCycleContinuation.Prove(profile, "relative-test", 2);
            Require(witness.BoundaryDistance >= 10, "The continuation proof must retain a full relative-anchor horizon.");
            var first = RoomCycleContinuation.Freeze(profile, 5, 0, witness, "relative-test", Array.Empty<RoomPlacement>(), new Dictionary<BudgetGroupId, int>());
            Require(first.Outcome == RoomPlanOutcome.Success, first.Diagnostic);
            var next = RoomCycleContinuation.Freeze(profile, 5, 1, witness, "relative-test", first.Placements, new Dictionary<BudgetGroupId, int>());
            Require(next.Outcome == RoomPlanOutcome.Success, next.Diagnostic);
            Require(first.Placements.Single(p => p.RoomId == Room(2)).GlobalStep == 6 && next.Placements.Single(p => p.RoomId == Room(2)).GlobalStep == 16, "Relative position was lost across continuation.");
            var audit = new RoomCommittedCycleAudit();
            audit.Check(profile, Cycle(profile, first), witness.BoundaryAfter(0, "relative-test"));
            audit.Check(profile, Cycle(profile, next, 1), first.Placements.Concat(witness.BoundaryAfter(1, "relative-test")));
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void LateOrdinaryBindingCannotIntroduceAnOutOfWindowTargetOrRemoveAnAnchor()
        {
            var profile = Profile(); var plan = RoomProfilePlanner.Solve(profile, 0); var cycle = Cycle(profile, plan);
            var ordinary = plan.Placements.First(p => p.GlobalStep == 2);
            Require(RoomRelativePlacementCheck.CanRebind(profile, cycle, null, ordinary, Room(1)), "Valid ordinary binding was rejected.");
            Require(!RoomRelativePlacementCheck.CanRebind(profile, cycle, null, ordinary, Room(2)), "Late binding bypassed the relative window.");
            Require(!RoomRelativePlacementCheck.CanRebind(profile, cycle, null, plan.Placements.First(p => p.GlobalStep == 1), Room(1)), "Late binding removed a frozen anchor.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void PercentRangesAndToleranceStayInsideTheAnchorRooms()
        {
            var range = new RoomRelativePlacementRule(Id(301), Select(2), new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3)),
                new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3)), 25, 75);
            foreach (int step in new[] { 3, 4, 8, 9 })
            {
                var demands = new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }), Demand(3, 2, new[] { step }, true) };
                var result = RoomPlanner.Solve(new RoomPlanProblem(1, 0, 11, demands, relativeRules: new[] { range }));
                Require((result.Outcome == RoomPlanOutcome.Success) == (step == 4 || step == 8), "Percentage interval was rounded incorrectly.");
            }
            var wide = Between(tolerance: 100);
            var outside = new[] { Demand(1, 3, new[] { 3 }), Demand(2, 3, new[] { 11 }), Demand(3, 2, new[] { 2 }, true) };
            Require(RoomPlanner.Solve(new RoomPlanProblem(0, 0, 11, outside, relativeRules: new[] { wide })).Outcome == RoomPlanOutcome.Infeasible, "Tolerance must not spill outside an interval.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void EvenSizedMidpointRoundsTowardTheEndAndMissingAnchorsRejectOnlyPresentTargets()
        {
            var demands = new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 10 }), Demand(3, 2, new[] { 5, 6 }, true) };
            var result = RoomPlanner.Solve(new RoomPlanProblem(0, 0, 10, demands, relativeRules: new[] { Between() }));
            Require(result.Outcome == RoomPlanOutcome.Success && result.Placements.Single(p => p.RoomId == Room(2)).GlobalStep == 6, "Even midpoint tie policy changed.");
            Require(RoomPlanner.Solve(new RoomPlanProblem(0, 0, 10, new[] { Demand(1, 2, new[] { 5 }, true) }, relativeRules: new[] { Between() })).Outcome == RoomPlanOutcome.Infeasible, "A present target without an interval was accepted.");
            Require(RoomPlanner.Solve(new RoomPlanProblem(0, 0, 10, new[] { Demand(1, 1, new[] { 5 }) }, relativeRules: new[] { Between() })).Outcome == RoomPlanOutcome.Success, "A relative rule must not generate a missing target.");
        }

#if UNITY_EDITOR
        [Test]
#endif
        public void AnchorPaddingExcludesAdjacentRoomsWithoutRemovingOtherRoomSlots()
        {
            var rule = new RoomRelativePlacementRule(Id(302), Select(2), new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3)),
                new RoomRelativeAnchor(RoomRelativeAnchorKind.MatchingRooms, Select(3)), 0, 100, toleranceSteps: 100, startPaddingSteps: 1, endPaddingSteps: 1);
            foreach (int step in new[] { 2, 3, 9, 10 })
            {
                var demands = new[] { Demand(1, 3, new[] { 1 }), Demand(2, 3, new[] { 11 }), Demand(3, 2, new[] { step }, true) };
                var result = RoomPlanner.Solve(new RoomPlanProblem(0, 0, 11, demands, relativeRules: new[] { rule }));
                Require((result.Outcome == RoomPlanOutcome.Success) == (step == 3 || step == 9), "Anchor padding did not exclude exactly the adjacent room slots.");
            }
        }
    }
}
