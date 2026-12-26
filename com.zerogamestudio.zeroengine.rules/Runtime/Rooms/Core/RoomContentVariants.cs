using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public sealed class RoomPoolWindow
    {
        public int FirstStep { get; }
        public int LastStep { get; }
        public IReadOnlyList<RoomCandidate> Rooms { get; }
        public RoomPoolWindow(int firstStep, int lastStep, IEnumerable<RoomCandidate> rooms)
        {
            if (firstStep < 1 || lastStep < firstStep) throw new ArgumentException("Invalid content window.");
            FirstStep = firstStep; LastStep = lastStep; Rooms = RoomCandidate.Freeze(rooms);
        }
    }

    public sealed class RoomContentVariant
    {
        public string Id { get; }
        public int Weight { get; }
        public RoomPoolWindow OrdinaryRooms { get; }
        public IReadOnlyDictionary<PlacementRuleId, IReadOnlyList<RoomCandidate>> RuleRooms { get; }
        public RoomContentVariant(string id, int weight, RoomPoolWindow ordinaryRooms,
            IReadOnlyDictionary<PlacementRuleId, IReadOnlyList<RoomCandidate>> ruleRooms)
        {
            Id = StableIdentity.Normalize(id);
            if (weight <= 0) throw new ArgumentOutOfRangeException(nameof(weight));
            Weight = weight;
            OrdinaryRooms = ordinaryRooms ?? throw new ArgumentNullException(nameof(ordinaryRooms));
            var pools = (ruleRooms ?? throw new ArgumentNullException(nameof(ruleRooms)))
                .ToDictionary(pair => pair.Key, pair => RoomCandidate.Freeze(pair.Value));
            if (pools.Keys.Any(value => !value.IsValid)) throw new ArgumentException("Variant rule identities must be resolved.");
            RuleRooms = new ReadOnlyDictionary<PlacementRuleId, IReadOnlyList<RoomCandidate>>(pools);
        }
    }

    public sealed class RoomVariantGroup
    {
        public string Id { get; }
        public int BaseWeight { get; }
        public IReadOnlyList<RoomContentVariant> Variants { get; }
        public RoomVariantGroup(string id, int baseWeight, IEnumerable<RoomContentVariant> variants)
        {
            Id = StableIdentity.Normalize(id);
            if (baseWeight < 0) throw new ArgumentOutOfRangeException(nameof(baseWeight));
            var values = (variants ?? throw new ArgumentNullException(nameof(variants))).ToArray();
            if (values.Length == 0 || values.Any(value => value == null) || values.Select(value => value.Id).Distinct().Count() != values.Length ||
                values.Select(value => (value.OrdinaryRooms.FirstStep, value.OrdinaryRooms.LastStep)).Distinct().Count() != 1)
                throw new ArgumentException("A variant group needs unique alternatives for one explicit window.");
            BaseWeight = baseWeight;
            Variants = Array.AsReadOnly(values.OrderBy(value => value.Id, StringComparer.Ordinal).ToArray());
        }
    }

    public sealed class RoomContentSelection
    {
        public RoomPlanningProfile Profile { get; }
        public IReadOnlyDictionary<string, string> Decisions { get; }
        internal RoomContentSelection(RoomPlanningProfile profile, IDictionary<string, string> decisions)
        { Profile = profile; Decisions = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(decisions, StringComparer.Ordinal)); }
    }

    public static class RoomContentVariants
    {
        public static RoomContentSelection Select(RoomPlanningProfile source, IEnumerable<RoomVariantGroup> groups, uint seed, int cycleIndex,
            IEnumerable<string> allowedVariantIds = null, IReadOnlyDictionary<string, string> fixedDecisions = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (cycleIndex < 0) throw new ArgumentOutOfRangeException(nameof(cycleIndex));
            var all = (groups ?? throw new ArgumentNullException(nameof(groups))).ToArray();
            if (all.Any(value => value == null) || all.Select(value => value.Id).Distinct().Count() != all.Length ||
                all.SelectMany(value => value.Variants).Select(value => value.Id).Distinct().Count() != all.Sum(value => value.Variants.Count))
                throw new ArgumentException("Content group and variant identities must be unique.");
            var windows = all.Select(group => group.Variants[0].OrdinaryRooms).OrderBy(value => value.FirstStep).ToArray();
            if (windows.Any(value => value.LastStep > source.CycleLength) || windows.Skip(1).Select((value, index) => value.FirstStep <= windows[index].LastStep).Any(value => value))
                throw new ArgumentException("Variant windows must be disjoint and inside the profile.");
            var allowed = allowedVariantIds == null ? null : new HashSet<string>(allowedVariantIds.Select(StableIdentity.Normalize), StringComparer.Ordinal);
            var knownIds = new HashSet<string>(all.SelectMany(value => value.Variants).Select(value => value.Id), StringComparer.Ordinal);
            if (allowed != null && allowed.Any(value => !knownIds.Contains(value))) throw new ArgumentException("Content policy names an undeclared variant.");
            var recorded = fixedDecisions == null ? null : new Dictionary<string, string>(fixedDecisions, StringComparer.Ordinal);
            if (recorded != null && (recorded.Count != all.Length || all.Any(group => !recorded.ContainsKey(group.Id))))
                throw new ArgumentException("Persisted content decisions must identify every current group exactly once.");
            var rules = source.Rules.ToDictionary(rule => rule.Id);
            foreach (var variant in all.SelectMany(group => group.Variants))
            {
                if (source.OrdinaryOverrides.Any(window => window.FirstStep <= variant.OrdinaryRooms.LastStep && window.LastStep >= variant.OrdinaryRooms.FirstStep))
                    throw new ArgumentException("A content variant overlaps an already specialized ordinary pool.");
                foreach (var replacement in variant.RuleRooms)
                    if (!rules.TryGetValue(replacement.Key, out var rule) || rule.FirstStep < variant.OrdinaryRooms.FirstStep || rule.LastStep > variant.OrdinaryRooms.LastStep)
                        throw new ArgumentException("Variant rule replacement is unknown or outside its window.");
            }
            var pools = source.OrdinaryOverrides.ToList();
            var decisions = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var group in all.OrderBy(value => value.Id, StringComparer.Ordinal))
            {
                var eligible = group.Variants.Where(value => allowed == null || allowed.Contains(value.Id)).ToArray();
                ulong total = (ulong)group.BaseWeight;
                foreach (var variant in eligible) total = checked(total + (ulong)variant.Weight);
                if (total == 0) throw new InvalidOperationException("Content policy leaves no legal branch for group " + group.Id);
                RoomContentVariant selected = null;
                if (recorded != null)
                {
                    string value = recorded[group.Id];
                    if (value == string.Empty)
                    {
                        if (group.BaseWeight == 0) throw new ArgumentException("Persisted base branch is disabled.");
                    }
                    else
                    {
                        string id = StableIdentity.Normalize(value);
                        selected = eligible.SingleOrDefault(variant => variant.Id == id) ?? throw new ArgumentException("Persisted content branch is unavailable.");
                    }
                }
                else
                {
                    var rng = RoomPlanRandom.For(seed, "room-content-variant", source.Id.Value + "/" + group.Id + "/" + cycleIndex.ToString(CultureInfo.InvariantCulture));
                    ulong ticket = rng.Below(total);
                    if (ticket >= (ulong)group.BaseWeight)
                    {
                        ticket -= (ulong)group.BaseWeight;
                        foreach (var variant in eligible)
                        {
                            if (ticket < (ulong)variant.Weight) { selected = variant; break; }
                            ticket -= (ulong)variant.Weight;
                        }
                    }
                }
                decisions.Add(group.Id, selected?.Id ?? string.Empty);
                if (selected == null) continue;
                pools.Add(selected.OrdinaryRooms);
                foreach (var pair in selected.RuleRooms)
                {
                    if (!rules.TryGetValue(pair.Key, out var rule) || rule.FirstStep < selected.OrdinaryRooms.FirstStep || rule.LastStep > selected.OrdinaryRooms.LastStep)
                        throw new ArgumentException("Variant rule replacement is unknown or outside its window.");
                    rules[pair.Key] = new RoomPlanningRule(rule.Id, rule.GroupId, rule.Optional, rule.SingleDoor,
                        rule.FirstStep, rule.LastStep, rule.Count.Min, rule.Count.Max, pair.Value, rule.RequiredDoorIndex);
                }
            }
            var profile = new RoomPlanningProfile(source.Id, source.Budget, source.Stages, rules.Values, source.RoomLimits,
                source.GroupLimits, source.GroupDistances, source.MinimumSpecialDistance, source.SearchLimit,
                source.MaximumConsecutiveSpecialSteps, pools, source.OrdinaryDrawPolicy, source.DistinctRoomsWithinStep, source.RelativeRules);
            return new RoomContentSelection(profile, decisions);
        }
    }
}
