using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class IncidentRecoveryTests
    {
        private static WorldIncident Example(long revision,IncidentPhase phase) =>
            new WorldIncident(123,92,revision,revision,1000,2,8,phase,IncidentTraits.Hazard,
                new IncidentPoint(1,0,4),30,60,90,new[]{new IncidentParticipant(9,2,IncidentInjury.Wounded),
                    new IncidentParticipant(8,2,IncidentInjury.Dead)},2,1);

        [Test]
        public void AClosedIncidentRemainsClosedAfterRestoreAndCountsNamedVictimsOnce()
        {
            var inbox=new IncidentInbox(123,8);
            var start=Example(1,IncidentPhase.Began);
            var close=Example(2,IncidentPhase.Ended);
            Assert.AreEqual(IncidentReceipt.Accepted,inbox.Observe(start,1));
            Assert.AreEqual(IncidentReceipt.Accepted,inbox.Observe(close,2));
            var save=inbox.Capture();
            var restored=IncidentInbox.Restore(123,8,save);
            Assert.AreEqual(3,restored[0].Wounded);
            Assert.AreEqual(2,restored[0].Deaths);
            Assert.AreEqual(IncidentReceipt.Duplicate,restored.Observe(close,3));
            Assert.AreEqual(IncidentReceipt.Stale,restored.Observe(start,4));
            Assert.AreEqual(IncidentReceipt.Closed,restored.Observe(Example(3,IncidentPhase.Changed),4));
            Assert.True(restored.TryRetireThrough(92,6));
            Assert.AreEqual(IncidentReceipt.Stale,IncidentInbox.Restore(123,8,restored.Capture()).Observe(start,7));
            save.Facts[0].Members[0].Person=save.Facts[0].Members[1].Person;
            Assert.Throws<ArgumentException>(()=>IncidentInbox.Restore(123,8,save));
        }

        [Test]
        public void RecoveredAssignmentsRequireTheNewReceiptAndCannotBeFulfilledTwice()
        {
            var inbox=new IncidentInbox(123,8);
            inbox.Observe(new WorldIncident(123,92,1,1,1000,2,8,IncidentPhase.Began,IncidentTraits.None,
                new IncidentPoint(1,0,4),20,8,3,new[]{new IncidentParticipant(9,2,IncidentInjury.Wounded)}),1);
            var desk=new IncidentAssignments(inbox,4);
            var profile=new WitnessProfile(14,WitnessRole.Medic|WitnessRole.OnDuty,2,95,85,99,99,60,50,45,-1);
            var mind=new WitnessResponse(123,profile,new ReactionRules());
            var sight=new WitnessView(2,new IncidentPoint(2,0,6),new IncidentPoint(0,0,-1));
            var eyes=new Senses();
            ReactionIntent selected=default;
            for(int t=1;t<=300;t++)
            {
                var next=mind.Advance(t,inbox,sight,eyes);
                if(next.RequestsAuthority){selected=next;break;}
            }
            Assert.AreEqual(WitnessAction.Rescue,selected.Action);
            Assert.AreEqual(9,selected.Patient);
            Assert.AreEqual(SelectionStatus.Proposed,desk.Select(selected.Since,92,selected.Action,selected.Patient,
                1,new[]{new ReactionBid(selected,1,90)},out var assignment));
            var restored=IncidentAssignments.Restore(IncidentInbox.Restore(123,8,inbox.Capture()),4,desk.Capture());
            Assert.True(restored.TryPending(assignment.Sequence,out var renewed));
            Assert.False(restored.Resolve(assignment,true));
            Assert.True(restored.Resolve(renewed,true));
            Assert.False(restored.Resolve(renewed,true));
            var closed=IncidentAssignments.Restore(inbox,4,restored.Capture());
            Assert.False(closed.TryPending(renewed.Sequence,out _));
        }

        private sealed class Senses : IIncidentConditions
        {
            public WitnessConditions Read(in WitnessProfile witness,in WitnessView view,WorldIncident fact)=>
                new WitnessConditions(100,100,WitnessOptions.AidReachable | WitnessOptions.RecognisesPeople |
                    WitnessOptions.FriendlyVictim);
        }
    }
}
