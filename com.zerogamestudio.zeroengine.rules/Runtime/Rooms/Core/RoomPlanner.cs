using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public static class RoomPlanner
    {
        public static RoomPlanResult Solve(RoomPlanProblem problem)
        {
            if (problem == null) throw new ArgumentNullException(nameof(problem));
            return new Search(problem).Run();
        }

        private sealed class Frame
        {
            internal int Demand;
            internal RoomPlacement[] Choices;
            internal int[] ChoiceDemands;
            internal int Next;
            internal int AssignedDemand = -1;
        }

        internal sealed class Search
        {
            private readonly RoomPlanProblem problem;
            private readonly RoomPlacement[][] ranked;
            private readonly RoomPlacement[] assigned;
            private readonly int[][] candidateSteps;
            private readonly bool[] done;
            private readonly Dictionary<RoomId, RoomReuseLimit> reuse;
            private readonly Dictionary<StageId, StageOpportunityLimit> stages;
            private readonly Dictionary<string, int[]> interchangeable = new Dictionary<string, int[]>(StringComparer.Ordinal);
            private readonly HashSet<int> forcedSpecialUnavailable;
            private readonly RoomRelativePlacementCheck relative;
            private HashSet<long> specialSteps;
            private bool specialPositionsFit, stageMinimumsFit;
            private readonly Dictionary<int, List<RoomPlacement>> placementsByStep;
            private readonly List<RoomPlacement> placedSpecials;
            private readonly RoomPlacement[] boundarySpecials;
            private readonly Dictionary<int, int[]> fillersByStep;
            private readonly Dictionary<(StageId Stage, int Cycle), List<int>> guaranteedStageDomains;
            private int evaluated;
            private int evaluationLimit;
            private int depth;
            private bool initialized;
            private readonly List<Frame> stack = new List<Frame>();
            internal bool IsComplete { get; private set; }
            internal int EvaluatedCandidates => evaluated;
            private bool exhausted;
            private string diagnostic = "No legal joint room/position allocation.";

            internal Search(RoomPlanProblem problem)
            {
                this.problem = problem;
                reuse = problem.RoomLimits.ToDictionary(value => value.RoomId);
                if (!problem.RepeatingPeriod && reuse.Count == 0)
                {
                    placementsByStep = new Dictionary<int, List<RoomPlacement>>();
                    placedSpecials = new List<RoomPlacement>();
                    boundarySpecials = problem.BoundaryPlacements.Where(value => value.IsSpecial).ToArray();
                }
                var identitySensitive = new HashSet<RoomId>(reuse.Keys);
                foreach (var rule in problem.RelativeRules)
                {
                    identitySensitive.UnionWith(rule.Target.Rooms);
                    if (rule.Start.Selector != null) identitySensitive.UnionWith(rule.Start.Selector.Rooms);
                    if (rule.End.Selector != null) identitySensitive.UnionWith(rule.End.Selector.Rooms);
                }
                if (problem.OrdinaryDrawPolicy == OrdinaryRoomDrawPolicy.ShuffleBag)
                    foreach (var room in problem.Demands.Where(demand => demand.FillOnlyIfEmpty).SelectMany(demand => demand.Options).Select(option => option.RoomId))
                        identitySensitive.Add(room);
                ranked = problem.Demands.Select(demand => RankDistinctFeasibilityChoices(demand, identitySensitive)
                    .Select(option => RoomPlacement.FromRankedOption(demand, option)).ToArray()).ToArray();
                if (problem.RelativeRules.Count > 0) relative = new RoomRelativePlacementCheck(problem);
                if (problem.RelativeRules.Any(rule => rule.CountPerInterval.HasValue && !rule.CountWindowOnly))
                    for (int index = 0; index < ranked.Length; index++)
                        ranked[index] = ranked[index].Where(relative.AllowsFixedCountedPosition).ToArray();
                var forced = Enumerable.Range(0, ranked.Length)
                    .Where(index => !problem.Demands[index].FillOnlyIfEmpty && ranked[index].Length == 1)
                    .Select(index => (Index: index, Placement: ranked[index][0])).ToArray();
                // A fixed primary door can block a candidate without suppressing the
                // whole step. Remove such conflicts before deriving quota windows and
                // capacity; otherwise backtracking keeps counting occupied doors.
                for (int index = 0; index < ranked.Length; index++)
                    if (!problem.Demands[index].FillOnlyIfEmpty)
                        ranked[index] = ranked[index].Where(candidate => forced.All(value =>
                            value.Index == index || Compatible(candidate, value.Placement))).ToArray();
                assigned = new RoomPlacement[ranked.Length];
                candidateSteps = ranked.Select(options => options.Select(option => option.GlobalStep).Distinct().OrderBy(step => step).ToArray()).ToArray();
                forcedSpecialUnavailable = new HashSet<int>(Enumerable.Range(0, problem.Demands.Count)
                    .Where(index => candidateSteps[index].Length == 1 && !problem.Demands[index].FillOnlyIfEmpty &&
                        (problem.Demands[index].IsSpecial || problem.Demands[index].Options.All(option => option.SingleDoor)))
                    .Select(index => candidateSteps[index][0]));
                done = new bool[ranked.Length];
                fillersByStep = Enumerable.Range(0, ranked.Length)
                    .Where(index => problem.Demands[index].FillOnlyIfEmpty && ranked[index].Length > 0)
                    .GroupBy(index => ranked[index][0].GlobalStep).ToDictionary(group => group.Key, group => group.ToArray());
                stages = problem.StageLimits.ToDictionary(value => value.StageId);
                var groups = new List<List<int>>();
                for (int i = 0; i < problem.Demands.Count; i++)
                {
                    var demand = problem.Demands[i];
                    if (demand.FillOnlyIfEmpty) continue;
                    var group = groups.FirstOrDefault(indices => SameDomain(problem.Demands[indices[0]], demand));
                    if (group == null) groups.Add(new List<int> { i }); else group.Add(i);
                }
                foreach (var group in groups.Where(indices => indices.Count > 1))
                {
                    foreach (int index in group) interchangeable.Add(problem.Demands[index].Id, group.ToArray());
                    PruneEquivalentOccurrenceWindows(group);
                }
                guaranteedStageDomains = new Dictionary<(StageId, int), List<int>>();
                for (int index = 0; index < ranked.Length; index++)
                {
                    var demand = problem.Demands[index];
                    if (!demand.IsSpecial || demand.Optional) continue;
                    foreach (var coordinate in ranked[index].Select(option => (option.StageId, QuotaCycle(option.GlobalStep))).Distinct())
                    {
                        if (!stages.TryGetValue(coordinate.StageId, out var limit) || limit.MinimumGuaranteed == 0) continue;
                        if (!guaranteedStageDomains.TryGetValue(coordinate, out var indices))
                            guaranteedStageDomains.Add(coordinate, indices = new List<int>());
                        indices.Add(index);
                    }
                }
            }

            private void PruneEquivalentOccurrenceWindows(IReadOnlyList<int> equivalents)
            {
                var demand = problem.Demands[equivalents[0]];
                if (!demand.IsSpecial || problem.MinimumSpecialStepDistance == 0) return;
                int separation = problem.MinimumSpecialStepDistance;
                if (problem.GroupDistances.TryGetValue(demand.GroupId.Value, out int groupGap))
                    separation = Math.Max(separation, groupGap);
                int[] positions = candidateSteps[equivalents[0]].Where(step => !forcedSpecialUnavailable.Contains(step)).ToArray();
                var earliest = new List<int>();
                foreach (int step in positions)
                    if (earliest.Count == 0 || (long)step - earliest[earliest.Count - 1] >= separation) earliest.Add(step);
                var latest = new List<int>();
                for (int i = positions.Length - 1; i >= 0; i--)
                    if (latest.Count == 0 || (long)latest[latest.Count - 1] - positions[i] >= separation) latest.Add(positions[i]);
                // These bounds depend only on the shared authored window and fixed nodes.
                // Compute them once instead of proving the same quota capacity per scan.
                for (int ordinal = 0; ordinal < equivalents.Count; ordinal++)
                {
                    int index = equivalents[ordinal];
                    int after = equivalents.Count - ordinal - 1;
                    ranked[index] = earliest.Count < equivalents.Count ? Array.Empty<RoomPlacement>() : ranked[index]
                        .Where(option => option.GlobalStep >= earliest[ordinal] && option.GlobalStep <= latest[after]).ToArray();
                }
            }

            private static bool SameDomain(RoomPlacementDemand left, RoomPlacementDemand right) =>
                left.RuleId == right.RuleId && left.GroupId == right.GroupId && left.Optional == right.Optional &&
                left.Options.Count == right.Options.Count && left.Options.Zip(right.Options, (a, b) =>
                    a.GlobalStep == b.GlobalStep && a.DoorIndex == b.DoorIndex && a.StageId == b.StageId &&
                    a.RoomId == b.RoomId && a.Weight == b.Weight && a.SingleDoor == b.SingleDoor).All(equal => equal);

            private IEnumerable<RoomPlacementOption> RankDistinctFeasibilityChoices(RoomPlacementDemand demand, ISet<RoomId> identitySensitive)
            {
                // Keep the first weighted choice only when room identity cannot affect any
                // remaining constraint. Reuse limits, same-step uniqueness and the ordinary
                // bag retain every candidate. This removes equivalent failed search branches,
                // not a possible layout or a constrained-room alternative.
                var seen = new HashSet<(int Step, int Door, StageId Stage, bool Single)>();
                bool rankOnePerPosition = !problem.DistinctRoomsWithinStep && identitySensitive.Count == 0;
                foreach (var option in RoomPlanRandom.Rank(demand, problem.Seed, rankOnePerPosition))
                    if (problem.DistinctRoomsWithinStep || identitySensitive.Contains(option.RoomId) ||
                        seen.Add((option.GlobalStep, option.DoorIndex, option.StageId, option.SingleDoor)))
                        yield return option;
            }

            internal RoomPlanResult Run() => Advance(problem.SearchLimit, problem.SearchLimit);

            internal RoomPlanResult Advance(int candidateSlice, int availableBudget)
            {
                if (IsComplete || candidateSlice <= 0 || availableBudget <= 0)
                    throw new InvalidOperationException("Only an unfinished search with positive remaining budget can advance.");
                evaluationLimit = (int)Math.Min(problem.SearchLimit, (long)evaluated + availableBudget);
                long sliceLimit = (long)evaluated + candidateSlice;
                if (!initialized)
                {
                    initialized = true;
                    if (relative != null && !relative.CanMeetFixedIntervalMinimums(ranked.SelectMany(options => options), out string reason))
                    {
                        diagnostic = reason;
                        return Failure(RoomPlanOutcome.Infeasible);
                    }
                    if (!FixedRunCountsWithinLimits()) return Failure(RoomPlanOutcome.Infeasible);
                    if (!HasEnoughSpecialPositions()) return Failure(RoomPlanOutcome.Infeasible);
                    // Mandatory singleton domains have no branch to revisit.
                    for (int index = 0; index < ranked.Length; index++)
                    {
                        if (problem.Demands[index].FillOnlyIfEmpty || ranked[index].Length != 1) continue;
                        if (!CanPlace(ranked[index][0]))
                            return Failure(exhausted ? RoomPlanOutcome.SearchBudgetExceeded : RoomPlanOutcome.Infeasible);
                        SetAssignment(index, ranked[index][0]);
                        done[index] = true;
                    }
                }
                // Explicit frames avoid a call-stack limit for long configured routes.
                while (true)
                {
                    if (depth == stack.Count)
                    {
                        if (done.All(value => value))
                        {
                            if (MeetsMinimums() && SkippedFillersAreCovered() && RelativeAllowed(null))
                            {
                                IsComplete = true;
                                return new RoomPlanResult(RoomPlanOutcome.Success, assigned.Where(value => value != null), evaluated, string.Empty);
                            }
                        }
                        else
                        {
                            // Yield only between frames so a candidate scan never needs
                            // replaying. The shared hard limit still applies inside scans.
                            if (evaluated >= sliceLimit)
                            {
                                bool terminal = evaluated >= evaluationLimit;
                                diagnostic = terminal ? "Candidate evaluation limit reached." : "Placement search yielded its candidate slice.";
                                return Failure(RoomPlanOutcome.SearchBudgetExceeded, terminal);
                            }
                            Frame next = SelectFrame();
                            if (exhausted) return Failure(RoomPlanOutcome.SearchBudgetExceeded);
                            if (next != null) stack.Add(next);
                        }
                        if (depth == stack.Count)
                        {
                            if (depth == 0) return Failure(RoomPlanOutcome.Infeasible);
                            depth--;
                            continue;
                        }
                    }

                    Frame frame = stack[depth];
                    if (frame.AssignedDemand >= 0)
                    {
                        SetAssignment(frame.AssignedDemand, null);
                        done[frame.AssignedDemand] = false;
                        frame.AssignedDemand = -1;
                    }
                    if (frame.Next < frame.Choices.Length)
                    {
                        int demand = frame.ChoiceDemands == null ? frame.Demand : frame.ChoiceDemands[frame.Next];
                        SetAssignment(demand, frame.Choices[frame.Next++]);
                        done[demand] = true;
                        frame.AssignedDemand = demand;
                        depth++;
                        continue;
                    }
                    stack.RemoveAt(depth);
                    if (depth == 0) return Failure(RoomPlanOutcome.Infeasible);
                    depth--;
                }
            }

            private void SetAssignment(int index, RoomPlacement placement)
            {
                var previous = assigned[index];
                bool specialChanged = previous?.IsSpecial == true || placement?.IsSpecial == true;
                if (specialChanged)
                    specialSteps = null;
                if (previous != null && previous.IsSpecial && !previous.Optional ||
                    placement != null && placement.IsSpecial && !placement.Optional)
                    stageMinimumsFit = false;
                if (specialChanged || previous?.SingleDoor == true || placement?.SingleDoor == true)
                    specialPositionsFit = false;
                if (placementsByStep != null)
                {
                    if (previous != null)
                    {
                        placementsByStep[previous.GlobalStep].Remove(previous);
                        if (previous.IsSpecial) placedSpecials.Remove(previous);
                    }
                    if (placement != null)
                    {
                        if (!placementsByStep.TryGetValue(placement.GlobalStep, out var step))
                            placementsByStep.Add(placement.GlobalStep, step = new List<RoomPlacement>());
                        step.Add(placement);
                        if (placement.IsSpecial) placedSpecials.Add(placement);
                    }
                }
                assigned[index] = placement;
            }

            private Frame SelectFrame()
            {
                if (!CanMeetStageMinimums() || !CanMeetRoomMinimums()) return null;
                if (!HasEnoughSpecialPositions()) return null;
                if (relative != null && relative.TryFindUnfilledMidpoint(assigned, done, out var target, out int midpoint, out string reason))
                    return SelectMidpointFrame(target, midpoint, reason);
                bool hasRequired = Enumerable.Range(0, done.Length).Any(index => !done[index] && !problem.Demands[index].FillOnlyIfEmpty);
                Frame best = null;
                IEnumerable<int> pending = Enumerable.Range(0, done.Length).Where(index => !done[index] &&
                    (!hasRequired || !problem.Demands[index].FillOnlyIfEmpty));
                if (!hasRequired && problem.OrdinaryDrawPolicy == OrdinaryRoomDrawPolicy.ShuffleBag)
                    pending = pending.OrderBy(index => ranked[index][0].GlobalStep).ThenBy(index => ranked[index][0].DoorIndex).Take(1);
                foreach (int index in pending)
                {
                    RoomPlacement[] choices;
                    if (problem.Demands[index].FillOnlyIfEmpty && BaseDoorOccupied(ranked[index][0]))
                        choices = new RoomPlacement[] { null };
                    else
                    {
                        var valid = new List<RoomPlacement>();
                        ISet<RoomId> bag = problem.Demands[index].FillOnlyIfEmpty && problem.OrdinaryDrawPolicy == OrdinaryRoomDrawPolicy.ShuffleBag
                            ? RemainingOrdinaryPool(index) : null;
                        foreach (RoomPlacement candidate in ranked[index])
                        {
                            if (CanPlace(candidate, bag)) valid.Add(candidate);
                            if (exhausted) return null;
                            // Stable-ID ties keep the earlier demand. Once this pool
                            // reaches the current best size, its tail cannot win MRV.
                            if (best != null && valid.Count >= best.Choices.Length) break;
                        }
                        if (best != null && valid.Count >= best.Choices.Length) continue;
                        // A later filler may choose SingleDoor and suppress this slot.
                        // Keep that branch, but require an actual suppressor at the leaf.
                        if (problem.Demands[index].FillOnlyIfEmpty && CanBeSuppressedLater(index))
                            valid.Add(null);
                        choices = valid.ToArray();
                    }
                    if (choices.Length == 0)
                    {
                        diagnostic = "No remaining candidates for demand " + problem.Demands[index].Id;
                        return null;
                    }
                    // Demands have stable ID ordering; ties never use dictionary enumeration.
                    if (best == null || choices.Length < best.Choices.Length)
                        best = new Frame { Demand = index, Choices = choices };
                    // One is the smallest branchable domain. A later empty domain can
                    // be detected after this forced choice without rescanning every pool.
                    if (choices.Length == 1) return best;
                }
                return best;
            }

            private Frame SelectMidpointFrame(RoomPlacementSelector target, int midpoint, string reason)
            {
                // Branch on which existing opportunity fills the midpoint. A branch always
                // keeps the opportunity's original owner, ranked options and budget.
                var choices = new List<RoomPlacement>();
                var demands = new List<int>();
                for (int index = 0; index < ranked.Length; index++)
                {
                    if (done[index] || !problem.Demands[index].IsSpecial || problem.Demands[index].Optional) continue;
                    foreach (var candidate in ranked[index])
                    {
                        if (candidate.GlobalStep != midpoint || !target.Matches(candidate)) continue;
                        if (CanPlace(candidate))
                        {
                            choices.Add(candidate);
                            demands.Add(index);
                        }
                        if (exhausted) return null;
                    }
                }
                if (choices.Count > 0)
                    return new Frame { Choices = choices.ToArray(), ChoiceDemands = demands.ToArray() };
                diagnostic = reason;
                return null;
            }

            private bool BaseDoorOccupied(RoomPlacement filler)
            {
                if (placementsByStep == null)
                    return assigned.Any(other => other != null && !other.Optional && other.GlobalStep == filler.GlobalStep &&
                        (other.DoorIndex == filler.DoorIndex || other.SingleDoor));
                if (!placementsByStep.TryGetValue(filler.GlobalStep, out var step)) return false;
                foreach (var other in step)
                    if (!other.Optional && (other.DoorIndex == filler.DoorIndex || other.SingleDoor)) return true;
                return false;
            }

            private ISet<RoomId> RemainingOrdinaryPool(int index)
            {
                RoomPlacement current = ranked[index][0];
                var drawn = new HashSet<RoomId>();
                foreach (int previous in Enumerable.Range(0, assigned.Length).Where(value => assigned[value] != null && !assigned[value].Optional &&
                             QuotaCycle(assigned[value].GlobalStep) == QuotaCycle(current.GlobalStep) &&
                             (assigned[value].GlobalStep < current.GlobalStep || assigned[value].GlobalStep == current.GlobalStep && assigned[value].DoorIndex < current.DoorIndex))
                             .OrderBy(value => assigned[value].GlobalStep).ThenBy(value => assigned[value].DoorIndex))
                {
                    if (problem.Demands[previous].FillOnlyIfEmpty)
                    {
                        RoomId[] pool = ranked[previous].Select(value => value.RoomId).Distinct().ToArray();
                        if (pool.All(drawn.Contains)) drawn.ExceptWith(pool);
                    }
                    drawn.Add(assigned[previous].RoomId);
                }
                var candidates = new HashSet<RoomId>(ranked[index].Select(value => value.RoomId));
                if (!candidates.All(drawn.Contains)) candidates.ExceptWith(drawn);
                return candidates;
            }

            private bool CanBeSuppressedLater(int index)
            {
                RoomPlacement filler = ranked[index][0];
                // This runs after all required demands have been assigned. A pending filler
                // only has candidates at its own coordinate.
                foreach (int otherIndex in fillersByStep[filler.GlobalStep])
                {
                    if (otherIndex == index || done[otherIndex]) continue;
                    foreach (var other in ranked[otherIndex])
                        if (other.DoorIndex == filler.DoorIndex || other.SingleDoor) return true;
                }
                return false;
            }

            private bool SkippedFillersAreCovered() => Enumerable.Range(0, done.Length).All(index =>
                !problem.Demands[index].FillOnlyIfEmpty || assigned[index] != null || BaseDoorOccupied(ranked[index][0]));

            private bool FixedRunCountsWithinLimits()
            {
                foreach (RoomReuseLimit limit in problem.RoomLimits.Where(value => value.RunCount.HasValue))
                {
                    problem.PriorRunRoomCounts.TryGetValue(limit.RoomId, out int previous);
                    int future = problem.BoundaryPlacements.Count(value => value.GlobalStep > problem.LastStep && value.RoomId == limit.RoomId);
                    if ((long)previous + future <= limit.RunCount.Value.Max) continue;
                    diagnostic = "Past and reserved future allocations exceed the run limit for room " + limit.RoomId;
                    return false;
                }
                return true;
            }

            private bool HasEnoughSpecialPositions()
            {
                if (specialPositionsFit) return true;
                int needed = problem.Demands.Count(value => value.IsSpecial);
                int gap = problem.MinimumSpecialStepDistance;
                if (needed == 0 || gap < 1) return true;
                var blocked = new HashSet<int>(problem.Demands.Where(value => !value.IsSpecial && !value.FillOnlyIfEmpty &&
                    value.Options.All(option => option.SingleDoor) && value.Options.Select(option => option.GlobalStep).Distinct().Count() == 1)
                    .Select(value => value.Options[0].GlobalStep));
                foreach (var placed in assigned.Where(value => value != null && !value.IsSpecial && value.SingleDoor)) blocked.Add(placed.GlobalStep);
                int[] forced = Enumerable.Range(0, problem.Demands.Count).Where(index => problem.Demands[index].IsSpecial &&
                        (assigned[index] != null || candidateSteps[index].Length == 1))
                    .Select(index => assigned[index]?.GlobalStep ?? candidateSteps[index][0]).OrderBy(value => value).ToArray();
                var forcedSet = new HashSet<int>(forced);
                int[] positions = Enumerable.Range(0, problem.Demands.Count).Where(index => problem.Demands[index].IsSpecial)
                    .SelectMany(index => assigned[index] == null ? candidateSteps[index] : new[] { assigned[index].GlobalStep })
                    .Distinct().Where(step => !blocked.Contains(step) && !problem.BoundaryPlacements.Any(boundary => boundary.IsSpecial &&
                        Math.Abs((long)step - boundary.GlobalStep) < gap)).OrderBy(value => value).ToArray();
                int capacity;
                if (forcedSet.Count != forced.Length || forced.Any(step => !positions.Contains(step)) ||
                    forced.Skip(1).Select((step, index) => (long)step - forced[index] < gap).Any(value => value)) capacity = 0;
                else if (gap > 1)
                {
                    long previous = long.MinValue / 2;
                    capacity = 0;
                    foreach (int step in positions.Where(step => forcedSet.Contains(step) || !forced.Any(value => Math.Abs((long)step - value) < gap)))
                        if ((long)step - previous >= gap) { previous = step; capacity++; }
                }
                else if (problem.MaximumConsecutiveSpecialSteps >= positions.Length) capacity = positions.Length;
                else
                {
                    int limit = problem.MaximumConsecutiveSpecialSteps;
                    var best = Enumerable.Repeat(-1, limit + 1).ToArray();
                    best[0] = 0;
                    long previous = long.MinValue / 2;
                    foreach (int step in positions)
                    {
                        if ((long)step - previous > 1)
                        {
                            int beforeGap = best.Max();
                            Array.Fill(best, -1);
                            best[0] = beforeGap;
                        }
                        var next = Enumerable.Repeat(-1, limit + 1).ToArray();
                        if (!forcedSet.Contains(step)) next[0] = best.Max();
                        for (int run = 0; run < limit; run++) if (best[run] >= 0) next[run + 1] = best[run] + 1;
                        best = next;
                        previous = step;
                    }
                    capacity = Math.Max(0, best.Max());
                }
                if (capacity >= needed)
                {
                    specialPositionsFit = true;
                    return true;
                }
                diagnostic = "Fixed nodes, windows and global spacing allow at most " + capacity + " special positions; " + needed + " are reserved.";
                return false;
            }

            private bool CanPlace(RoomPlacement candidate, ISet<RoomId> ordinaryBag = null)
            {
                if (evaluated >= evaluationLimit) { exhausted = true; diagnostic = "Candidate evaluation limit reached."; return false; }
                evaluated++;
                if (ordinaryBag != null && !ordinaryBag.Contains(candidate.RoomId)) return false;
                if (interchangeable.TryGetValue(candidate.OpportunityId, out var equivalents))
                {
                    foreach (int index in equivalents)
                    {
                        var other = assigned[index];
                        if (other == null) continue;
                        int identityOrder = StringComparer.Ordinal.Compare(candidate.OpportunityId, other.OpportunityId);
                        int positionOrder = candidate.GlobalStep.CompareTo(other.GlobalStep);
                        if (positionOrder == 0) positionOrder = candidate.DoorIndex.CompareTo(other.DoorIndex);
                        // Identical quota occurrences have no identity-specific constraints.
                        // Keep one canonical permutation while retaining every physical layout.
                        if (identityOrder < 0 && positionOrder >= 0 || identityOrder > 0 && positionOrder <= 0) return false;
                    }
                }
                if (problem.RepeatingPeriod)
                {
                    if (candidate.IsSpecial && problem.CycleLength < problem.MinimumSpecialStepDistance) return false;
                    if (candidate.IsSpecial && problem.GroupDistances.TryGetValue(candidate.GroupId.Value, out int groupPeriod) &&
                        problem.CycleLength < groupPeriod) return false;
                    if (reuse.TryGetValue(candidate.RoomId, out RoomReuseLimit recurring) &&
                        (recurring.RunCount.HasValue || problem.CycleLength < recurring.MinimumStepDistance)) return false;
                }
                if (!CompatibleWithPlaced(candidate)) return false;
                if (candidate.IsSpecial && !ConsecutiveSpecialStepsAllowed(candidate)) return false;
                if (!RelativeAllowed(candidate)) return false;

                if (reuse.TryGetValue(candidate.RoomId, out RoomReuseLimit room))
                {
                    int current = assigned.Count(other => other != null && other.RoomId == candidate.RoomId);
                    int inCycle = assigned.Count(other => other != null && other.RoomId == candidate.RoomId &&
                        QuotaCycle(other.GlobalStep) == QuotaCycle(candidate.GlobalStep));
                    if (inCycle >= room.CycleCount.Max) return false;
                    if (room.RunCount.HasValue)
                    {
                        problem.PriorRunRoomCounts.TryGetValue(candidate.RoomId, out int previous);
                        int reservedFuture = problem.BoundaryPlacements.Count(other => other.GlobalStep > problem.LastStep && other.RoomId == candidate.RoomId);
                        if ((long)previous + current + reservedFuture >= room.RunCount.Value.Max) return false;
                    }
                }
                if (candidate.IsSpecial && stages.TryGetValue(candidate.StageId, out StageOpportunityLimit stage))
                {
                    int current = assigned.Count(other => other != null && other.IsSpecial && other.StageId == candidate.StageId &&
                        QuotaCycle(other.GlobalStep) == QuotaCycle(candidate.GlobalStep));
                    if (current >= stage.MaximumTotal) return false;
                }
                return true;
            }

            private bool CompatibleWithPlaced(RoomPlacement candidate)
            {
                if (placementsByStep == null)
                {
                    foreach (var other in assigned)
                        if (other != null && !Compatible(candidate, other)) return false;
                    foreach (var other in problem.BoundaryPlacements)
                        if (!Compatible(candidate, other)) return false;
                    return true;
                }

                // In a non-wrapping cycle with no room reuse limits, ordinary doors
                // interact only within their step. At a seam only special spacing matters.
                if (placementsByStep.TryGetValue(candidate.GlobalStep, out var step))
                    foreach (var other in step)
                        if (!Compatible(candidate, other)) return false;
                if (!candidate.IsSpecial) return true;
                int minimum = problem.MinimumSpecialStepDistance;
                var group = candidate.GroupId.Value;
                problem.GroupDistances.TryGetValue(group, out int groupMinimum);
                if (minimum <= 1 && groupMinimum <= 1) return true; // The same step was checked above.
                return HasSpecialSpacing(candidate, placedSpecials, minimum, groupMinimum) &&
                    HasSpecialSpacing(candidate, boundarySpecials, minimum, groupMinimum);
            }

            private static bool HasSpecialSpacing(RoomPlacement candidate, IReadOnlyList<RoomPlacement> specials, int minimum, int groupMinimum)
            {
                foreach (var other in specials)
                {
                    long distance = Math.Abs((long)other.GlobalStep - candidate.GlobalStep);
                    if (distance != 0 && (distance < minimum || distance < groupMinimum && other.GroupId == candidate.GroupId))
                        return false;
                }
                return true;
            }

            private bool RelativeAllowed(RoomPlacement candidate)
            {
                if (relative == null || relative.Allows(assigned, done, candidate, out string reason)) return true;
                diagnostic = reason;
                return false;
            }

            private bool ConsecutiveSpecialStepsAllowed(RoomPlacement candidate)
            {
                int limit = problem.MaximumConsecutiveSpecialSteps;
                if (limit == int.MaxValue) return true;
                if (specialSteps == null)
                {
                    specialSteps = new HashSet<long>();
                    foreach (var placement in assigned)
                        if (placement != null && placement.IsSpecial) specialSteps.Add(placement.GlobalStep);
                    foreach (var boundary in problem.BoundaryPlacements)
                        if (boundary.IsSpecial) specialSteps.Add(boundary.GlobalStep);
                }
                bool added = specialSteps.Add(candidate.GlobalStep);
                try
                {
                    if (problem.RepeatingPeriod && specialSteps.Count == problem.CycleLength) return false;
                    int count = 1;
                    if (count > limit) return false;
                    for (int direction = -1; direction <= 1; direction += 2)
                    {
                        long step = candidate.GlobalStep;
                        for (int walked = 1; walked <= specialSteps.Count; walked++)
                        {
                            step += direction;
                            if (problem.RepeatingPeriod) step = (step - 1 + problem.CycleLength) % problem.CycleLength + 1;
                            if (!specialSteps.Contains(step)) break;
                            if (++count > limit) return false;
                        }
                    }
                    return true;
                }
                finally { if (added) specialSteps.Remove(candidate.GlobalStep); }
            }

            private bool Compatible(RoomPlacement candidate, RoomPlacement other)
            {
                long distance = Math.Abs((long)candidate.GlobalStep - other.GlobalStep);
                if (problem.RepeatingPeriod) distance = Math.Min(distance, problem.CycleLength - distance);
                if (distance == 0)
                {
                    if (candidate.SingleDoor || other.SingleDoor) return false;
                    // A conditional overlay may share a base door, but two base targets or two overlays cannot.
                    if (candidate.DoorIndex == other.DoorIndex && candidate.Optional == other.Optional) return false;
                    if (problem.DistinctRoomsWithinStep && candidate.RoomId == other.RoomId) return false;
                }
                if (candidate.IsSpecial && other.IsSpecial)
                {
                    if (distance < problem.MinimumSpecialStepDistance) return false;
                    if (candidate.GroupId == other.GroupId && problem.GroupDistances.TryGetValue(candidate.GroupId.Value, out int minimum) &&
                        distance < minimum) return false;
                }
                if (candidate.RoomId == other.RoomId && reuse.TryGetValue(candidate.RoomId, out RoomReuseLimit limit) &&
                    distance < limit.MinimumStepDistance) return false;
                return true;
            }

            private bool CanMeetStageMinimums()
            {
                if (stageMinimumsFit) return true;
                foreach (StageOpportunityLimit stage in problem.StageLimits)
                for (int cycle = QuotaCycle(problem.FirstStep); cycle <= QuotaCycle(problem.LastStep); cycle++)
                {
                    if (stage.MinimumGuaranteed == 0) continue;
                    int available = 0;
                    if (guaranteedStageDomains.TryGetValue((stage.StageId, cycle), out var domains))
                        foreach (int index in domains)
                        {
                            // Pending demands can still use this stage. An assigned demand only
                            // contributes to the stage and quota cycle it actually occupies.
                            var placed = assigned[index];
                            if (!done[index] || placed != null && placed.StageId == stage.StageId && QuotaCycle(placed.GlobalStep) == cycle)
                                if (++available >= stage.MinimumGuaranteed) break;
                        }
                    if (available < stage.MinimumGuaranteed)
                    {
                        diagnostic = "Insufficient guaranteed opportunities in stage " + stage.StageId;
                        return false;
                    }
                }
                stageMinimumsFit = true;
                return true;
            }

            private int QuotaCycle(int step) => (step - 1) / problem.QuotaCycleLength;

            private bool CanMeetRoomMinimums()
            {
                foreach (var limit in problem.RoomLimits)
                for (int cycle = QuotaCycle(problem.FirstStep); cycle <= QuotaCycle(problem.LastStep); cycle++)
                {
                    int present = assigned.Count(value => value != null && value.RoomId == limit.RoomId && QuotaCycle(value.GlobalStep) == cycle);
                    int possible = Enumerable.Range(0, done.Length).Count(index => !done[index] && ranked[index].Any(value => value.RoomId == limit.RoomId && QuotaCycle(value.GlobalStep) == cycle));
                    if ((long)present + possible < limit.CycleCount.Min)
                    { diagnostic = "Insufficient eligible positions for room " + limit.RoomId + " minimum " + limit.CycleCount.Min; return false; }
                }
                return true;
            }

            private bool MeetsMinimums()
            {
                foreach (var limit in problem.RoomLimits)
                {
                    for (int cycle = QuotaCycle(problem.FirstStep); cycle <= QuotaCycle(problem.LastStep); cycle++)
                        if (!limit.CycleCount.Contains(assigned.Count(value => value != null && value.RoomId == limit.RoomId && QuotaCycle(value.GlobalStep) == cycle))) return false;
                    if (limit.RunCount.HasValue)
                    {
                        problem.PriorRunRoomCounts.TryGetValue(limit.RoomId, out int prior);
                        if ((long)prior + assigned.Count(value => value != null && value.RoomId == limit.RoomId) < limit.RunCount.Value.Min) return false;
                    }
                }
                foreach (StageOpportunityLimit stage in problem.StageLimits)
                for (int cycle = QuotaCycle(problem.FirstStep); cycle <= QuotaCycle(problem.LastStep); cycle++)
                    if (assigned.Count(value => value != null && value.IsSpecial && !value.Optional && value.StageId == stage.StageId &&
                        QuotaCycle(value.GlobalStep) == cycle) < stage.MinimumGuaranteed) return false;
                return true;
            }

            private RoomPlanResult Failure(RoomPlanOutcome outcome, bool terminal = true)
            {
                IsComplete = terminal;
                return new RoomPlanResult(outcome, Array.Empty<RoomPlacement>(), evaluated, diagnostic);
            }
        }
    }
}
