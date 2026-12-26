using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public enum RoomRelativeAnchorKind { MatchingRooms, StageStart, StageEnd, CycleStart, CycleEnd }
    public enum RoomRelativePairing { NearestFollowing, FirstStartToLastEnd }

    // Selectors are compiled against the catalog. Labels and Unity objects never enter the planner.
    public sealed class RoomPlacementSelector
    {
        public IReadOnlyList<RoomId> Rooms { get; }
        public IReadOnlyList<PlacementRuleId> Rules { get; }
        public IReadOnlyList<PlacementRuleId> ExcludedRules { get; }
        public bool RestrictRules { get; }
        public bool? Special { get; }
        public bool? Conditional { get; }
        private readonly HashSet<RoomId> rooms;
        private readonly HashSet<PlacementRuleId> rules, excluded;

        public RoomPlacementSelector(IEnumerable<RoomId> rooms, IEnumerable<PlacementRuleId> rules = null,
            bool restrictRules = false, IEnumerable<PlacementRuleId> excludedRules = null,
            bool? special = null, bool? conditional = null)
        {
            this.rooms = new HashSet<RoomId>(rooms ?? throw new ArgumentNullException(nameof(rooms)));
            this.rules = new HashSet<PlacementRuleId>(rules ?? Array.Empty<PlacementRuleId>());
            excluded = new HashSet<PlacementRuleId>(excludedRules ?? Array.Empty<PlacementRuleId>());
            if (this.rooms.Any(id => !id.IsValid) || this.rules.Concat(excluded).Any(id => !id.IsValid))
                throw new ArgumentException("Relative placement selectors require resolved identities.");
            Rooms = Array.AsReadOnly(this.rooms.OrderBy(id => id).ToArray());
            Rules = Array.AsReadOnly(this.rules.OrderBy(id => id).ToArray());
            ExcludedRules = Array.AsReadOnly(excluded.OrderBy(id => id).ToArray());
            RestrictRules = restrictRules; Special = special; Conditional = conditional;
        }

        public bool Matches(RoomPlacement placement) => Matches(placement.RoomId, placement.RuleId, placement.IsSpecial, placement.Optional);
        public bool Matches(RoomPlacementDemand demand, RoomPlacementOption option) => Matches(option.RoomId, demand.RuleId, demand.IsSpecial, demand.Optional);
        private bool Matches(RoomId room, PlacementRuleId rule, bool special, bool conditional) =>
            rooms.Contains(room) && (!RestrictRules || rules.Contains(rule)) && !excluded.Contains(rule) &&
            (!Special.HasValue || Special.Value == special) && (!Conditional.HasValue || Conditional.Value == conditional);
    }

    public sealed class RoomRelativeAnchor
    {
        public RoomRelativeAnchorKind Kind { get; }
        public RoomPlacementSelector Selector { get; }
        public RoomRelativeAnchor(RoomRelativeAnchorKind kind, RoomPlacementSelector selector = null)
        {
            if (!Enum.IsDefined(typeof(RoomRelativeAnchorKind), kind) || kind == RoomRelativeAnchorKind.MatchingRooms && selector == null)
                throw new ArgumentException("A matching anchor needs a room selector.");
            Kind = kind; Selector = selector;
        }
    }

    public sealed class RoomRelativePlacementRule
    {
        public string Id { get; }
        public string DisplayName { get; }
        public RoomPlacementSelector Target { get; }
        public RoomRelativeAnchor Start { get; }
        public RoomRelativeAnchor End { get; }
        public RoomRelativePairing Pairing { get; }
        public bool SameStage { get; }
        public int MinimumPercent { get; }
        public int MaximumPercent { get; }
        public int ToleranceSteps { get; }
        public int StartPaddingSteps { get; }
        public int EndPaddingSteps { get; }
        public RoomCountRange? CountPerInterval { get; }
        public bool CountWindowOnly { get; }
        public RoomRelativePlacementRule(string id, RoomPlacementSelector target, RoomRelativeAnchor start,
            RoomRelativeAnchor end, int minimumPercent = 50, int maximumPercent = 50, int toleranceSteps = 0,
            bool sameStage = false, RoomRelativePairing pairing = RoomRelativePairing.NearestFollowing, string displayName = null,
            int startPaddingSteps = 0, int endPaddingSteps = 0, RoomCountRange? countPerInterval = null,
            bool countWindowOnly = false)
        {
            Id = StableIdentity.Normalize(id);
            if (minimumPercent < 0 || maximumPercent > 100 || maximumPercent < minimumPercent || toleranceSteps < 0 || startPaddingSteps < 0 || endPaddingSteps < 0 ||
                !Enum.IsDefined(typeof(RoomRelativePairing), pairing)) throw new ArgumentException("Invalid relative position window.");
            Target = target ?? throw new ArgumentNullException(nameof(target));
            Start = start ?? throw new ArgumentNullException(nameof(start));
            End = end ?? throw new ArgumentNullException(nameof(end));
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName;
            MinimumPercent = minimumPercent; MaximumPercent = maximumPercent; ToleranceSteps = toleranceSteps;
            StartPaddingSteps = startPaddingSteps; EndPaddingSteps = endPaddingSteps;
            SameStage = sameStage; Pairing = pairing;
            if (countWindowOnly && (!countPerInterval.HasValue || Target.Special != true || Target.Conditional != false))
                throw new ArgumentException("A counted midpoint needs a range and must select guaranteed special entrances.");
            if (countPerInterval.HasValue)
            {
                countPerInterval.Value.Validate("Count per reference interval");
                if (!ReferenceEquals(Start, End) || Start.Kind != RoomRelativeAnchorKind.MatchingRooms ||
                    pairing != RoomRelativePairing.NearestFollowing || sameStage || minimumPercent != 50 || maximumPercent != 50 ||
                    toleranceSteps != 0 || startPaddingSteps != 0 || endPaddingSteps != 0)
                    throw new ArgumentException("Per-interval counts require adjacent matching-room midpoints.");
                if (!countWindowOnly && (!Target.RestrictRules || Target.Rules.Count != 1))
                    throw new ArgumentException("A count that restricts all placements to midpoints requires one placement rule.");
            }
            CountPerInterval = countPerInterval;
            CountWindowOnly = countWindowOnly;
        }
    }

    // A rule constrains opportunities, including conditional reservations, and does not allocate any new ones.
    public sealed class RoomRelativePlacementCheck
    {
        private readonly RoomPlanProblem problem;
        private readonly Entry[] entries;
        private readonly Span[] spans;
        private readonly bool wrap;
        private sealed class Span { internal int First, Last, Cycle; internal StageId Stage; }
        private sealed class Point { internal long Step; internal StageId Stage; internal int Cycle; }
        private sealed class Interval { internal Point Start, End; internal long First, Last; }
        private sealed class Entry
        {
            internal RoomRelativePlacementRule Rule;
            internal Point[] FixedStarts, FixedEnds;
            internal int[] Dynamic;
            internal Interval[] FixedIntervals;
            internal RoomPlacement[] BoundaryTargets = Array.Empty<RoomPlacement>();
            internal bool CheckBoundaryIntervals;
        }

        public RoomRelativePlacementCheck(RoomPlanProblem problem)
        {
            this.problem = problem ?? throw new ArgumentNullException(nameof(problem));
            spans = problem.Demands.SelectMany(d => d.Options).GroupBy(o => (o.StageId, Cycle(o.GlobalStep)))
                .Select(g => new Span { Stage = g.Key.StageId, Cycle = g.Key.Item2, First = g.Min(o => o.GlobalStep), Last = g.Max(o => o.GlobalStep) }).ToArray();
            wrap = problem.RepeatingPeriod || problem.RelativeRepeats && problem.BoundaryPlacements.Count == 0;
            entries = problem.RelativeRules.Select(rule =>
            {
                var starts = BoundaryPoints(rule.Start).ToList(); var ends = BoundaryPoints(rule.End).ToList();
                var dynamic = new HashSet<int>();
                Collect(rule.Start, starts, dynamic); Collect(rule.End, ends, dynamic);
                var entry = new Entry { Rule = rule, FixedStarts = starts.ToArray(), FixedEnds = ends.ToArray(), Dynamic = dynamic.OrderBy(i => i).ToArray() };
                if (rule.CountPerInterval.HasValue && problem.RelativeRepeats && problem.BoundaryPlacements.Count > 0)
                {
                    // A new anchor can also move a midpoint outside this cycle. Keep the
                    // already committed or reserved targets up to the nearest outer anchors.
                    var before = problem.BoundaryPlacements.LastOrDefault(p =>
                        p.GlobalStep < problem.FirstStep && rule.Start.Selector.Matches(p));
                    var after = problem.BoundaryPlacements.FirstOrDefault(p =>
                        p.GlobalStep > problem.LastStep && rule.End.Selector.Matches(p));
                    int first = before == null ? problem.FirstStep : before.GlobalStep + 1;
                    int last = after == null ? problem.LastStep : after.GlobalStep - 1;
                    entry.BoundaryTargets = problem.BoundaryPlacements
                        .Where(p => p.GlobalStep >= first && p.GlobalStep <= last && rule.Target.Matches(p)).ToArray();
                    entry.CheckBoundaryIntervals = true;
                }
                if (entry.Dynamic.Length == 0) entry.FixedIntervals = Pair(rule, entry.FixedStarts, entry.FixedEnds);
                return entry;
            }).ToArray();
        }

        private int Cycle(int step) => (step - 1) / problem.QuotaCycleLength;
        private Point At(RoomPlacement p) => new Point { Step = p.GlobalStep, Stage = p.StageId, Cycle = Cycle(p.GlobalStep) };
        private void Collect(RoomRelativeAnchor anchor, List<Point> points, ISet<int> dynamic)
        {
            if (anchor.Kind != RoomRelativeAnchorKind.MatchingRooms) return;
            points.AddRange(problem.BoundaryPlacements.Where(anchor.Selector.Matches).Select(At));
            for (int i = 0; i < problem.Demands.Count; i++)
            {
                var demand = problem.Demands[i];
                if (!demand.Options.Any(o => anchor.Selector.Matches(demand, o))) continue;
                if (!demand.FillOnlyIfEmpty && demand.Options.All(o => anchor.Selector.Matches(demand, o)) &&
                    demand.Options.All(o => o.GlobalStep == demand.Options[0].GlobalStep))
                {
                    var option = demand.Options[0];
                    points.Add(new Point { Step = option.GlobalStep, Stage = option.StageId, Cycle = Cycle(option.GlobalStep) });
                }
                else dynamic.Add(i);
            }
        }

        private IEnumerable<Point> BoundaryPoints(RoomRelativeAnchor anchor)
        {
            if (anchor.Kind == RoomRelativeAnchorKind.MatchingRooms) return Array.Empty<Point>();
            if (anchor.Kind == RoomRelativeAnchorKind.StageStart || anchor.Kind == RoomRelativeAnchorKind.StageEnd)
                return spans.Select(s => new Point { Step = anchor.Kind == RoomRelativeAnchorKind.StageStart ? (long)s.First - 1 : (long)s.Last + 1, Stage = s.Stage, Cycle = s.Cycle });
            return spans.GroupBy(s => s.Cycle).Select(g =>
            {
                var s = anchor.Kind == RoomRelativeAnchorKind.CycleStart ? g.OrderBy(x => x.First).First() : g.OrderByDescending(x => x.Last).First();
                return new Point { Step = anchor.Kind == RoomRelativeAnchorKind.CycleStart ? (long)s.First - 1 : (long)s.Last + 1, Stage = s.Stage, Cycle = s.Cycle };
            });
        }

        private Point[] Expand(IEnumerable<Point> source)
        {
            var points = source.GroupBy(p => (p.Step, p.Stage, p.Cycle)).Select(g => g.First()).ToArray();
            if (!wrap) return points.OrderBy(p => p.Step).ToArray();
            int cycles = problem.CycleLength / problem.QuotaCycleLength;
            return points.SelectMany(p => new[] { -1, 0, 1 }.Select(n => new Point
                { Step = p.Step + (long)n * problem.CycleLength, Stage = p.Stage, Cycle = p.Cycle + n * cycles })).OrderBy(p => p.Step).ToArray();
        }

        private Interval[] Pair(RoomRelativePlacementRule rule, IEnumerable<Point> startPoints, IEnumerable<Point> endPoints)
        {
            var starts = Expand(startPoints); var ends = Expand(endPoints); var result = new List<Interval>();
            // Adjacent stages share a boundary: the previous end (last + 1) sorts
            // after this start (first - 1). Pair each stage with its own end.
            bool pairWithinStage = rule.SameStage ||
                (rule.Pairing == RoomRelativePairing.NearestFollowing &&
                 rule.Start.Kind == RoomRelativeAnchorKind.StageStart &&
                 rule.End.Kind == RoomRelativeAnchorKind.StageEnd);
            foreach (var start in starts)
            {
                var eligible = ends.Where(end => end.Step > start.Step && (!pairWithinStage || end.Stage == start.Stage && end.Cycle == start.Cycle) &&
                    (rule.Pairing != RoomRelativePairing.FirstStartToLastEnd || end.Cycle == start.Cycle));
                var end = rule.Pairing == RoomRelativePairing.NearestFollowing ? eligible.FirstOrDefault() : eligible.LastOrDefault();
                if (end == null) continue;
                if (rule.Pairing == RoomRelativePairing.FirstStartToLastEnd && starts.Any(p => p.Step < start.Step && p.Cycle == start.Cycle &&
                    (!rule.SameStage || p.Stage == start.Stage && p.Cycle == start.Cycle))) continue;
                long first = start.Step + 1, last = end.Step - 1;
                if (last < first)
                {
                    if (rule.CountPerInterval.HasValue)
                        result.Add(new Interval { Start = start, End = end, First = first, Last = last });
                    continue;
                }
                // Percentages refer to the interior rooms. Even-sized midpoint ties round toward the end anchor.
                long lower = first + ((last - first) * rule.MinimumPercent + 50) / 100;
                long upper = first + ((last - first) * rule.MaximumPercent + 50) / 100;
                result.Add(new Interval { Start = start, End = end, First = Math.Max(first + rule.StartPaddingSteps, lower - rule.ToleranceSteps), Last = Math.Min(last - rule.EndPaddingSteps, upper + rule.ToleranceSteps) });
            }
            return result.ToArray();
        }

        public bool Allows(IReadOnlyList<RoomPlacement> assigned, IReadOnlyList<bool> done, RoomPlacement candidate, out string diagnostic)
        {
            diagnostic = null;
            if (entries.Length == 0) return true;
            var placements = assigned.Where(p => p != null && p.OpportunityId != candidate?.OpportunityId)
                .Concat(candidate == null ? Array.Empty<RoomPlacement>() : new[] { candidate }).ToArray();
            foreach (var entry in entries)
            {
                if (entry.Dynamic.Any(i => !done[i] && problem.Demands[i].Id != candidate?.OpportunityId)) continue;
                if (entry.Rule.CountPerInterval.HasValue && entry.FixedIntervals != null &&
                    candidate != null && !entry.Rule.Target.Matches(candidate)) continue;
                var intervals = ResolvedIntervals(entry, placements);
                if (!Check(entry, intervals, placements, candidate == null, out diagnostic)) return false;
            }
            return true;
        }

        private Interval[] ResolvedIntervals(Entry entry, IEnumerable<RoomPlacement> placements) =>
            entry.FixedIntervals ?? Pair(entry.Rule,
                entry.FixedStarts.Concat(placements.Where(p => entry.Rule.Start.Kind == RoomRelativeAnchorKind.MatchingRooms && entry.Rule.Start.Selector.Matches(p)).Select(At)),
                entry.FixedEnds.Concat(placements.Where(p => entry.Rule.End.Kind == RoomRelativeAnchorKind.MatchingRooms && entry.Rule.End.Selector.Matches(p)).Select(At)));

        internal bool TryFindUnfilledMidpoint(IReadOnlyList<RoomPlacement> assigned, IReadOnlyList<bool> done,
            out RoomPlacementSelector target, out int step, out string diagnostic)
        {
            foreach (var entry in entries)
            {
                var rule = entry.Rule;
                if (!rule.CountWindowOnly || rule.CountPerInterval.Value.Min == 0 || entry.Dynamic.Any(index => !done[index])) continue;
                var placements = assigned.Where(placement => placement != null).ToArray();
                var targets = placements.Where(rule.Target.Matches).Concat(entry.BoundaryTargets).ToArray();
                foreach (var interval in ResolvedIntervals(entry, placements).Where(OwnsMidpoint))
                {
                    if (targets.Count(placement => Contains(rule, interval, placement)) >= rule.CountPerInterval.Value.Min) continue;
                    target = rule.Target;
                    step = interval.First <= interval.Last ? (int)interval.First : 0;
                    diagnostic = IntervalLabel(rule, interval) + " cannot reach its minimum of " + rule.CountPerInterval.Value.Min + ".";
                    return true;
                }
            }
            target = null;
            step = 0;
            diagnostic = null;
            return false;
        }

        public bool Validate(IEnumerable<RoomPlacement> source, out string diagnostic)
        {
            diagnostic = null;
            var placements = source.ToArray();
            foreach (var entry in entries)
            {
                // Persisted choices are authoritative, including formerly singleton anchors.
                var all = placements.Concat(problem.BoundaryPlacements).ToArray();
                var intervals = Pair(entry.Rule,
                    BoundaryPoints(entry.Rule.Start).Concat(all.Where(p => entry.Rule.Start.Kind == RoomRelativeAnchorKind.MatchingRooms && entry.Rule.Start.Selector.Matches(p)).Select(At)),
                    BoundaryPoints(entry.Rule.End).Concat(all.Where(p => entry.Rule.End.Kind == RoomRelativeAnchorKind.MatchingRooms && entry.Rule.End.Selector.Matches(p)).Select(At)));
                if (!Check(entry, intervals, placements, true, out diagnostic)) return false;
            }
            return true;
        }

        internal bool AllowsFixedCountedPosition(RoomPlacement placement) =>
            entries.All(entry => !entry.Rule.CountPerInterval.HasValue || entry.Rule.CountWindowOnly || entry.FixedIntervals == null ||
                !entry.Rule.Target.Matches(placement) || entry.FixedIntervals.Any(interval => Contains(entry.Rule, interval, placement)));

        internal bool CanMeetFixedIntervalMinimums(IEnumerable<RoomPlacement> candidates, out string diagnostic)
        {
            foreach (var entry in entries)
            {
                if (entry.FixedIntervals == null || !(entry.Rule.CountPerInterval is RoomCountRange count) || count.Min == 0) continue;
                var eligible = candidates.Where(entry.Rule.Target.Matches).ToArray();
                var windows = entry.FixedIntervals.Where(OwnsMidpoint).ToArray();
                if (entry.Rule.CountWindowOnly)
                {
                    long required = (long)windows.Length * count.Min;
                    int demandCapacity = eligible.Where(placement => windows.Any(interval => Contains(entry.Rule, interval, placement)))
                        .Select(placement => placement.OpportunityId).Distinct().Count();
                    if (demandCapacity < required)
                    {
                        diagnostic = "Relative rule '" + entry.Rule.DisplayName + "' needs " + required +
                            " midpoint entrances, but this count allocation has only " + demandCapacity + " eligible opportunities.";
                        return false;
                    }
                }
                foreach (var interval in windows)
                {
                    int capacity = eligible.Where(placement => Contains(entry.Rule, interval, placement))
                        .Select(placement => (placement.GlobalStep, placement.DoorIndex)).Distinct().Count();
                    if (capacity >= count.Min) continue;
                    diagnostic = IntervalLabel(entry.Rule, interval) + " needs at least " + count.Min +
                        " entrances, but only " + capacity + " eligible door slots are available.";
                    return false;
                }
            }
            diagnostic = null;
            return true;
        }

        private bool Check(Entry entry, Interval[] intervals, RoomPlacement[] placements, bool complete, out string diagnostic)
        {
            var rule = entry.Rule;
            var targets = placements.Where(p => p.GlobalStep >= problem.FirstStep && p.GlobalStep <= problem.LastStep &&
                rule.Target.Matches(p)).Concat(entry.BoundaryTargets).ToArray();
            foreach (var target in targets)
            {
                if (rule.CountWindowOnly || intervals.Any(interval => Contains(rule, interval, target))) continue;
                diagnostic = "Relative rule '" + rule.DisplayName + "' has no allowed interval at step " +
                    target.GlobalStep + " for room " + target.RoomId + ". Counts and weights were not relaxed.";
                return false;
            }

            if (rule.CountPerInterval is RoomCountRange count)
            {
                foreach (var interval in intervals.Where(interval => OwnsMidpoint(interval) || entry.CheckBoundaryIntervals &&
                             interval.Start.Step <= problem.LastStep && interval.End.Step >= problem.FirstStep))
                {
                    int actual = targets.Count(placement => Contains(rule, interval, placement));
                    if (actual <= count.Max && (!complete || actual >= count.Min)) continue;
                    diagnostic = IntervalLabel(rule, interval) + " has " + actual + " entrances, required range " + count + ".";
                    return false;
                }
            }
            diagnostic = null;
            return true;
        }

        // Each midpoint belongs to one cycle, including a pair that crosses a cycle boundary.
        private bool OwnsMidpoint(Interval interval) =>
            interval.First >= problem.FirstStep && interval.First <= problem.LastStep;

        private bool Contains(RoomRelativePlacementRule rule, Interval interval, RoomPlacement placement) =>
            placement.GlobalStep >= interval.First && placement.GlobalStep <= interval.Last &&
            (!rule.SameStage || placement.StageId == interval.Start.Stage && Cycle(placement.GlobalStep) == interval.Start.Cycle);

        private static string IntervalLabel(RoomRelativePlacementRule rule, Interval interval) =>
            "Relative rule '" + rule.DisplayName + "', interval " + interval.Start.Step + "–" + interval.End.Step +
            " (midpoint " + interval.First + ")";

        public static RoomPlanProblem FrozenProblem(RoomPlanningProfile profile, RoomPlanCycle cycle, IEnumerable<RoomPlacement> boundaries = null)
        {
            var demands = cycle.Doors.Select(door =>
            {
                var p = door.Placement;
                return new RoomPlacementDemand(p.OpportunityId, p.RuleId,
                    new[] { new RoomPlacementOption(p.GlobalStep, p.DoorIndex, p.StageId, p.RoomId, singleDoor: p.SingleDoor) }, p.GroupId, p.Optional);
            });
            return new RoomPlanProblem(0, cycle.Index, cycle.Length, demands, boundaryPlacements: boundaries,
                relativeRules: profile.RelativeRules, relativeRepeats: profile.Budget.Scope == BudgetScope.Cycle);
        }

        public static bool CanRebind(RoomPlanningProfile profile, RoomPlanCycle cycle, IEnumerable<RoomPlacement> boundaries,
            RoomPlacement original, RoomId room)
        {
            if (profile.RelativeRules.Count == 0) return true;
            var option = new RoomPlacementOption(original.GlobalStep, original.DoorIndex, original.StageId, room, singleDoor: original.SingleDoor);
            var candidate = new RoomPlacement(new RoomPlacementDemand(original.OpportunityId, original.RuleId, new[] { option }, original.GroupId, original.Optional), option);
            // Late visited-bag selection cannot add/remove the anchors of an already frozen interval.
            foreach (var rule in profile.RelativeRules)
            foreach (var anchor in new[] { rule.Start, rule.End })
                if (anchor.Kind == RoomRelativeAnchorKind.MatchingRooms && anchor.Selector.Matches(original) != anchor.Selector.Matches(candidate)) return false;
            var replacements = cycle.Doors.Select(d => d.Placement.OpportunityId == original.OpportunityId ? candidate : d.Placement);
            return new RoomRelativePlacementCheck(FrozenProblem(profile, cycle, boundaries)).Validate(replacements, out _);
        }
    }
}
