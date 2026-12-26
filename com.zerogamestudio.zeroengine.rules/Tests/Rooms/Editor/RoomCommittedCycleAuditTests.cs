using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
namespace ZeroEngine.Rooms.Tests
{
    public sealed class RoomCommittedCycleAuditTests
    {
        private static RoomId Room(int n)=>new RoomId(n.ToString("x32"));
        private static readonly StageId stage=new StageId(5.ToString("x32"));
        private static RoomPlanningProfile Profile()=>new RoomPlanningProfile(new GenerationProfileId(1.ToString("x32")),
            new SpecialRoomBudget(0,0,BudgetScope.Run),new[]{
                new RoomPlanningStage(stage,4,2,new[]{new RoomCandidate(Room(2),1)},0,0)
            },new[]{
                new RoomPlanningRule(new PlacementRuleId(8.ToString("x32")),null,false,true,1,1,1,1,new[]{new RoomCandidate(Room(3),1)},0)
            },Array.Empty<RoomReuseLimit>(),Array.Empty<BudgetGroupLimit>(),new Dictionary<BudgetGroupId,int>(),
            distinctRoomsWithinStep:false);
        private static RoomPlanCycle Cycle(RoomPlanningProfile p)
        {
            var result=RoomProfilePlanner.Solve(p,3);
            Assert.That(result.Outcome,Is.EqualTo(RoomPlanOutcome.Success));
            return new RoomPlanCycle(0,4,result.Placements.Select(row=>new RoomDoorPlan(row)));
        }
        [Test] public void ValidFrozenChoicesAreVerifiedWithoutPlanningAgain()
        {
            var p=Profile();var saved=Cycle(p);new RoomCommittedCycleAudit().Check(p,saved);
        }
        [Test] public void ANewValidFingerprintCannotPutAnotherRoomInTheAuthoredStart()
        {
            var p=Profile();var saved=Cycle(p);var old=saved.GetDoors(1).Single().Placement;
            var option=new RoomPlacementOption(1,0,stage,Room(2),singleDoor:true);
            var demand=new RoomPlacementDemand(old.OpportunityId,old.RuleId,new[]{option});
            var replacement=new RoomDoorPlan(new RoomPlacement(demand,option));
            var forged=new RoomPlanCycle(0,4,saved.Doors.Select(d=>d.Placement.OpportunityId==old.OpportunityId?replacement:d));
            Assert.That(forged.Fingerprint,Is.Not.EqualTo(saved.Fingerprint));
            Assert.Throws<ArgumentException>(()=>new RoomCommittedCycleAudit().Check(p,forged));
        }
        [Test] public void AContiguousLookingPlanCannotDropOneRequiredOrdinaryDoor()
        {
            var p=Profile();var saved=Cycle(p);
            var missing=new RoomPlanCycle(0,4,saved.Doors.Where(d=>d.Placement.GlobalStep!=3||d.Placement.DoorIndex!=1));
            Assert.Throws<ArgumentException>(()=>new RoomCommittedCycleAudit().Check(p,missing));
        }
    }
}
