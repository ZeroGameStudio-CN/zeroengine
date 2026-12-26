using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    public sealed class PeriodicRoomWitness
    {
        public int CycleLength { get; }
        public int PeriodCycles { get; }
        public string RulesFingerprint { get; }
        public IReadOnlyList<RoomPlacement> Placements { get; }
        public int BoundaryDistance { get; }
        public string Identity { get; }

        private PeriodicRoomWitness(int cycleLength, int periodCycles, string fingerprint,
            IReadOnlyList<RoomPlacement> placements, int boundaryDistance)
        {
            CycleLength = cycleLength;
            PeriodCycles = periodCycles;
            RulesFingerprint = fingerprint;
            Placements = Array.AsReadOnly(placements.ToArray());
            BoundaryDistance = boundaryDistance;
            Identity = ComputeIdentity();
        }

        public static bool TryBuild(RoomPlanProblem prototype, string rulesFingerprint,
            IEnumerable<BudgetGroupLimit> groupLimits, int maximumPeriodCycles,
            out PeriodicRoomWitness witness, out RoomPlanOutcome outcome, out string diagnostic)
        {
            witness = null;
            outcome = RoomPlanOutcome.Infeasible;
            diagnostic = string.Empty;
            if (prototype == null) throw new ArgumentNullException(nameof(prototype));
            if (prototype.CycleIndex != 0 || prototype.RepeatingPeriod || prototype.BoundaryPlacements.Count != 0)
                throw new ArgumentException("A witness requires an unbound cycle-zero prototype.", nameof(prototype));
            if (maximumPeriodCycles <= 0 || string.IsNullOrWhiteSpace(rulesFingerprint))
                throw new ArgumentException("A finite witness bound and rules fingerprint are required.");
            BudgetGroupLimit[] limits = (groupLimits ?? throw new ArgumentNullException(nameof(groupLimits))).ToArray();
            if (limits.Any(value => value == null) || limits.GroupBy(value => value.Id).Any(group => group.Count() > 1))
                throw new ArgumentException("Witness budget groups must be unique and non-null.");
            RoomPlacementDemand[] recurring = prototype.Demands.Where(value => value.RequiredForContinuation).ToArray();
            foreach (var group in recurring.Where(value => value.IsSpecial).GroupBy(value => value.GroupId.Value))
            {
                BudgetGroupLimit limit = limits.SingleOrDefault(value => value.Id == group.Key);
                if (limit == null || limit.Scope != BudgetScope.Cycle || group.Count() > limit.Count.Max)
                {
                    diagnostic = "Finite or missing group quota cannot sustain a recurring guarantee: " + group.Key;
                    return false;
                }
            }
            int remainingBudget = prototype.SearchLimit;
            for (int period = 1; period <= maximumPeriodCycles; period++)
            {
                var expanded = new List<RoomPlacementDemand>();
                for (int cycle = 0; cycle < period; cycle++)
                    foreach (RoomPlacementDemand demand in recurring)
                        expanded.Add(ShiftDemand(demand, checked(cycle * prototype.CycleLength), "period"));
                var problem = new RoomPlanProblem(prototype.Seed, 0, checked(prototype.CycleLength * period), expanded,
                    prototype.MinimumSpecialStepDistance, roomLimits: prototype.RoomLimits, stageLimits: prototype.StageLimits,
                    groupDistances: prototype.GroupDistances, distinctRoomsWithinStep: prototype.DistinctRoomsWithinStep,
                    searchLimit: remainingBudget, quotaCycleLength: prototype.CycleLength, repeatingPeriod: true,
                    maximumConsecutiveSpecialSteps: prototype.MaximumConsecutiveSpecialSteps, ordinaryDrawPolicy: prototype.OrdinaryDrawPolicy, relativeRules: prototype.RelativeRules, relativeRepeats: true);
                RoomPlanResult result = RoomPlanner.Solve(problem);
                remainingBudget -= result.EvaluatedCandidates;
                outcome = result.Outcome;
                diagnostic = result.Diagnostic;
                if (outcome == RoomPlanOutcome.Success)
                {
                    int distance = Math.Max(prototype.MinimumSpecialStepDistance,
                        Math.Max(prototype.GroupDistances.Values.DefaultIfEmpty(0).Max(),
                            prototype.RoomLimits.Select(value => value.MinimumStepDistance).DefaultIfEmpty(0).Max()));
                    if (prototype.MaximumConsecutiveSpecialSteps != int.MaxValue)
                        distance = Math.Max(distance, prototype.MaximumConsecutiveSpecialSteps);
                    if (prototype.RelativeRules.Count > 0) distance = Math.Max(distance, checked(prototype.CycleLength * period));
                    witness = new PeriodicRoomWitness(prototype.CycleLength, period, rulesFingerprint, result.Placements, distance);
                    return true;
                }
                if (outcome == RoomPlanOutcome.SearchBudgetExceeded || remainingBudget <= 0)
                {
                    outcome = RoomPlanOutcome.SearchBudgetExceeded;
                    diagnostic = "Periodic witness search exhausted its original candidate budget.";
                    return false;
                }
            }
            // Exhausting the configured period search does not prove no longer-period witness exists.
            outcome = RoomPlanOutcome.ContinuationUnproven;
            diagnostic = "No witness within the configured period bound; the profile must not be published as endlessly continuable.";
            return false;
        }

        public IReadOnlyList<RoomPlacement> CycleTemplate(int cycleIndex, string rulesFingerprint)
        {
            if (cycleIndex < 0 || !StringComparer.Ordinal.Equals(RulesFingerprint, rulesFingerprint))
                throw new ArgumentException("A cycle template requires its original rules and nonnegative cycle.");
            int relative = cycleIndex % PeriodCycles;
            int start = checked(relative * CycleLength + 1);
            int end = checked(start + CycleLength - 1);
            int offset = checked((cycleIndex - relative) * CycleLength);
            return Array.AsReadOnly(Placements.Where(placement => placement.GlobalStep >= start && placement.GlobalStep <= end).Select(placement =>
            {
                var option = new RoomPlacementOption(checked(placement.GlobalStep + offset), placement.DoorIndex, placement.StageId,
                    placement.RoomId, singleDoor: placement.SingleDoor);
                var demand = new RoomPlacementDemand(Derive(placement.OpportunityId, "cycle-template", offset), placement.RuleId,
                    new[] { option }, placement.GroupId, placement.Optional);
                return new RoomPlacement(demand, option);
            }).ToArray());
        }

        private string ComputeIdentity()
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write("pob.room-continuation/v1"); writer.Write(RulesFingerprint); writer.Write(CycleLength);
                writer.Write(PeriodCycles); writer.Write(BoundaryDistance); writer.Write(Placements.Count);
                foreach (var p in Placements.OrderBy(value => value.GlobalStep).ThenBy(value => value.DoorIndex)
                    .ThenBy(value => value.OpportunityId, StringComparer.Ordinal))
                {
                    writer.Write(p.RuleId.Value); writer.Write(p.GroupId?.Value ?? ""); writer.Write(p.Optional);
                    writer.Write(p.StageId.Value); writer.Write(p.RoomId.Value); writer.Write(p.GlobalStep); writer.Write(p.DoorIndex); writer.Write(p.SingleDoor);
                }
            }
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(stream.ToArray()).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
        }

        public IReadOnlyList<RoomPlacement> BoundaryAfter(int currentCycleIndex, string rulesFingerprint)
        {
            if (currentCycleIndex < 0) throw new ArgumentOutOfRangeException(nameof(currentCycleIndex));
            if (!StringComparer.Ordinal.Equals(RulesFingerprint, rulesFingerprint))
                throw new ArgumentException("A continuation witness cannot be reused with different rules.", nameof(rulesFingerprint));
            int firstFuture = checked((currentCycleIndex + 1) * CycleLength + 1);
            int end = checked(firstFuture + BoundaryDistance);
            int periodLength = checked(CycleLength * PeriodCycles);
            int firstPeriod = (firstFuture - 1) / periodLength;
            var result = new List<RoomPlacement>();
            for (int period = firstPeriod; (long)period * periodLength < end; period++)
            {
                int offset = checked(period * periodLength);
                foreach (RoomPlacement placement in Placements)
                {
                    int step = checked(offset + placement.GlobalStep);
                    if (step < firstFuture || step >= end) continue;
                    var option = new RoomPlacementOption(step, placement.DoorIndex, placement.StageId, placement.RoomId,
                        singleDoor: placement.SingleDoor);
                    var demand = new RoomPlacementDemand(Derive(placement.OpportunityId, "boundary", offset),
                        placement.RuleId, new[] { option }, placement.GroupId, placement.Optional);
                    result.Add(new RoomPlacement(demand, option));
                }
            }
            return Array.AsReadOnly(result.OrderBy(value => value.GlobalStep).ThenBy(value => value.DoorIndex).ToArray());
        }

        private static RoomPlacementDemand ShiftDemand(RoomPlacementDemand demand, int offset, string domain) =>
            new RoomPlacementDemand(Derive(demand.Id, domain, offset), demand.RuleId,
                demand.Options.Select(value => new RoomPlacementOption(checked(value.GlobalStep + offset), value.DoorIndex,
                    value.StageId, value.RoomId, value.Weight, value.SingleDoor)), demand.GroupId, demand.Optional, demand.FillOnlyIfEmpty, demand.RequiredForContinuation);

        private static string Derive(string id, string domain, int offset)
        {
            using var sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes("pob.room-plan/" + domain + "/" + id + "/" + offset.ToString(CultureInfo.InvariantCulture)));
            digest[6] = (byte)((digest[6] & 15) | 128);
            digest[8] = (byte)((digest[8] & 63) | 128);
            return string.Concat(digest.Take(16).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
        }
    }
}
