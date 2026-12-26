using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Rooms
{
    // Verify actual persisted choices against the frozen effective profile, including seams. Never solve or reroll on restore.
    public sealed class RoomCommittedCycleAudit
    {
        private readonly Dictionary<RoomId,int> lastRoom=new Dictionary<RoomId,int>();
        private readonly Dictionary<RoomId,int> runRoomCounts=new Dictionary<RoomId,int>();
        private readonly Dictionary<BudgetGroupId,int> lastGroup=new Dictionary<BudgetGroupId,int>();
        private int expectedIndex, previousSpecial, streak;
        public void Check(RoomPlanningProfile profile,RoomPlanCycle cycle, IEnumerable<RoomPlacement> relativeBoundaries = null)
        {
            if(profile==null||cycle==null||cycle.Index!=expectedIndex||cycle.Length!=profile.CycleLength)
                throw new ArgumentException("Committed cycle does not match its route/index.");
            var placements=cycle.Doors.Select(d=>d.Placement).ToArray();
            var counts=placements.GroupBy(p=>p.RuleId).ToDictionary(g=>g.Key,g=>g.Count());
            var ruleCounts=profile.Rules.Select(r=>counts.TryGetValue(r.Id,out int n)?n:0).ToArray();
            if(profile.Rules.Where((r,i)=>ruleCounts[i]<r.Count.Min||ruleCounts[i]>r.Count.Max).Any() ||
                !profile.Budget.Contains(placements.Count(p=>p.IsSpecial&&!p.Optional),placements.Count(p=>p.Optional)))
                throw new ArgumentException("Saved rules or opportunity totals differ from their scope.");
            var demands=RoomProfilePlanner.BuildDemands(profile,cycle.Index,ruleCounts);
            if(demands==null)throw new ArgumentException("The frozen route has an unavailable position.");
            var byId=demands.ToDictionary(d=>d.Id,StringComparer.Ordinal);
            var selected=new HashSet<string>(StringComparer.Ordinal);
            var baseline=placements.Where(p=>!p.Optional).ToDictionary(p=>(p.GlobalStep,p.DoorIndex));
            var single=new HashSet<int>(baseline.Values.Where(p=>p.SingleDoor).Select(p=>p.GlobalStep));
            foreach(var p in placements)
            {
                if(!selected.Add(p.OpportunityId)||!byId.TryGetValue(p.OpportunityId,out var demand) ||
                    p.RuleId!=demand.RuleId||p.GroupId!=demand.GroupId||p.Optional!=demand.Optional||
                    !demand.Options.Any(o=>o.RoomId==p.RoomId&&o.DoorIndex==p.DoorIndex&&o.GlobalStep==p.GlobalStep&&
                        o.StageId==p.StageId&&o.SingleDoor==p.SingleDoor))
                    throw new ArgumentException("A committed door is not an eligible target of its original rule/position.");
            }
            foreach(var demand in demands.Where(d=>!selected.Contains(d.Id)))
            {
                var slot=demand.Options[0];
                if(!demand.FillOnlyIfEmpty||!single.Contains(slot.GlobalStep)&&!baseline.ContainsKey((slot.GlobalStep,slot.DoorIndex)))
                    throw new ArgumentException("Saved plan dropped a required opportunity or ordinary door.");
            }
            foreach(var stage in profile.Stages)
            {
                var special=placements.Where(p=>p.StageId==stage.Id&&p.IsSpecial).ToArray();
                if(special.Length>stage.Limit.MaximumTotal||special.Count(p=>!p.Optional)<stage.Limit.MinimumGuaranteed)
                    throw new ArgumentException("Saved plan violates the stage distribution.");
            }
            // The run ledger validates run-scoped group totals with their actual expired reservations.
            foreach(var group in profile.GroupLimits)
                if(placements.Count(p=>p.GroupId==group.Id)>group.Count.Max || group.Scope==BudgetScope.Cycle && placements.Count(p=>p.GroupId==group.Id)<group.Count.Min)throw new ArgumentException("Saved group exceeds its cap.");
            var reuse=profile.RoomLimits.ToDictionary(l=>l.RoomId);
            var local=new Dictionary<RoomId,int>();
            foreach(var step in placements.GroupBy(p=>p.GlobalStep).OrderBy(g=>g.Key))
            {
                if(profile.DistinctRoomsWithinStep&&step.Select(p=>p.RoomId).Distinct().Count()!=step.Count())
                    throw new ArgumentException("Duplicate room in distinct-door step.");
                bool firstInStep=true;
                foreach(var p in step)
                {
                    if(p.IsSpecial)
                    {
                        if(previousSpecial!=0 && p.GlobalStep-previousSpecial<profile.MinimumSpecialDistance)
                            throw new ArgumentException("Committed special entrances are too close.");
                        if(firstInStep)
                        {
                            streak=previousSpecial!=0 && p.GlobalStep==previousSpecial+1?checked(streak+1):1;
                            if(streak>profile.MaximumConsecutiveSpecialSteps)throw new ArgumentException("Committed special streak exceeds its limit.");
                            firstInStep=false;
                        }
                        previousSpecial=p.GlobalStep;
                        var group=p.GroupId.Value;
                        if(lastGroup.TryGetValue(group,out int previous)&&profile.GroupDistances.TryGetValue(group,out int distance)&&p.GlobalStep-previous<distance)
                            throw new ArgumentException("Committed group violates its reuse distance.");
                        lastGroup[group]=p.GlobalStep;
                    }
                    if(!reuse.TryGetValue(p.RoomId,out var limit))continue;
                    if(lastRoom.TryGetValue(p.RoomId,out int recent)&&p.GlobalStep-recent<limit.MinimumStepDistance)
                        throw new ArgumentException("Committed room violates its reuse distance.");
                    local.TryGetValue(p.RoomId,out int count);runRoomCounts.TryGetValue(p.RoomId,out int all);
                    if(++count>limit.CycleCount.Max||limit.RunCount.HasValue&&all>=limit.RunCount.Value.Max)
                        throw new ArgumentException("Committed room reuse exceeds its cap.");
                    local[p.RoomId]=count;runRoomCounts[p.RoomId]=checked(all+1);lastRoom[p.RoomId]=p.GlobalStep;
                }
            }
            foreach(var limit in profile.RoomLimits)
                if(!limit.CycleCount.Contains(placements.Count(p=>p.RoomId==limit.RoomId)))
                    throw new ArgumentException("Committed room count is outside its range: "+limit.RoomId);
            if (profile.RelativeRules.Count > 0)
            {
                var problem = RoomRelativePlacementCheck.FrozenProblem(profile, cycle, relativeBoundaries);
                if (!new RoomRelativePlacementCheck(problem).Validate(placements, out string reason)) throw new ArgumentException(reason);
            }
            expectedIndex++;
        }
    }
}
