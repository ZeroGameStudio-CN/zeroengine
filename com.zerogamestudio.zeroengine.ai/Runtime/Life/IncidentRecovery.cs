using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    [Serializable]
    public struct IncidentMember
    {
        public long Person;
        public int Faction;
        public IncidentInjury Injury;
        public bool Instigator;
    }

    [Serializable]
    public sealed class IncidentRecord
    {
        public long Session,Event,Revision,At,Until;
        public int District,Kind,Threat,UnnamedWounded,UnnamedDead;
        public IncidentPhase Phase;
        public IncidentTraits Traits;
        public float X,Y,Z,Radius,SoundRadius;
        public IncidentMember[] Members;

        public static IncidentRecord Capture(WorldIncident value)
        {
            if(value==null)throw new ArgumentNullException(nameof(value));
            var result=new IncidentRecord {
                Session=value.Session,Event=value.Id,Revision=value.Revision,At=value.OccurredAt,Until=value.ExpiresAt,
                District=value.Region,Kind=value.Kind,Phase=value.Phase,Traits=value.Traits,Threat=value.Threat,
                X=value.Position.X,Y=value.Position.Y,Z=value.Position.Z,Radius=value.Range,SoundRadius=value.SoundRange,
                UnnamedDead=value.Deaths,UnnamedWounded=value.Wounded,Members=new IncidentMember[value.ParticipantCount]
            };
            for(int i=0;i<result.Members.Length;i++)
            {
                var p=value.ParticipantAt(i);
                if(p.Injury==IncidentInjury.Wounded)result.UnnamedWounded--;
                if(p.Injury==IncidentInjury.Dead)result.UnnamedDead--;
                result.Members[i]=new IncidentMember{Person=p.Id,Faction=p.Faction,Injury=p.Injury,Instigator=p.Instigator};
            }
            return result;
        }

        public WorldIncident Read()
        {
            if(Members==null || Members.Length>65536)throw new ArgumentException("Missing incident participants.");
            return new WorldIncident(Session,Event,Revision,At,Until,District,Kind,Phase,Traits,
                new IncidentPoint(X,Y,Z),Radius,SoundRadius,Threat,
                Array.ConvertAll(Members,m=>new IncidentParticipant(m.Person,m.Faction,m.Injury,m.Instigator)),
                UnnamedWounded,UnnamedDead);
        }
    }

    [Serializable]
    public sealed class IncidentArchive
    {
        public int Format,Capacity;
        public long Time,Session,RetiredThrough;
        public IncidentRecord[] Facts;
    }

    public sealed partial class IncidentInbox
    {
        public IncidentArchive Capture()
        {
            var records=new IncidentRecord[Count];
            for(int i=0;i<Count;i++)records[i]=IncidentRecord.Capture(_items[i]);
            return new IncidentArchive { Format=1,Capacity=Capacity,Session=Session,Time=Time,
                RetiredThrough=RetiredThrough,Facts=records };
        }

        public static IncidentInbox Restore(long session,int capacity,IncidentArchive save)
        {
            if(save==null || save.Format!=1 || save.Session!=session || save.Time<0 || save.RetiredThrough<0 ||
               save.Capacity!=capacity || save.Facts==null || save.Facts.Length>capacity)
                throw new ArgumentException("Incompatible perception archive.");
            var result=new IncidentInbox(session,capacity){Time=save.Time,RetiredThrough=save.RetiredThrough};
            var seen=new HashSet<long>();
            foreach(var row in save.Facts)
            {
                if(row==null || row.Session!=session || row.Event<=save.RetiredThrough || row.At>save.Time ||
                   !seen.Add(row.Event))throw new ArgumentException("Invalid incident frontier.");
                result._items[result.Count++]=row.Read();
            }
            return result;
        }
    }

    [Serializable]
    public struct AssignmentRecord
    {
        public long Assignment,Witness,Incident,Revision,Intent,Since,Review,Patient;
        public int Slot;
        public WitnessPhase Phase;
        public WitnessAction Action;
        public IncidentEvidence Evidence;
        public bool Completed;
    }

    [Serializable]
    public sealed class AssignmentCheckpoint
    {
        public int Format,Capacity;
        public long Session,Through,Time;
        public AssignmentRecord[] Requests;
    }

    public sealed partial class IncidentAssignments
    {
        public bool TryPending(long number,out ResponseAssignment request)
        {
            foreach(var e in _entries)
                if(!e.Completed && e.Assignment.Sequence==number && number>0){request=e.Assignment;return true;}
            request=default;
            return false;
        }
        public AssignmentCheckpoint Capture()
        {
            var records=new List<AssignmentRecord>();
            foreach(var row in _entries)
            {
                var a=row.Assignment;
                if(a.Sequence<1 || row.Completed && a.Intent.Incident<=_inbox.RetiredThrough)continue;
                var i=a.Intent;
                records.Add(new AssignmentRecord{Assignment=a.Sequence,Witness=i.Witness,Incident=i.Incident,
                    Revision=i.Revision,Intent=i.Sequence,Since=i.Since,Review=i.NextReview,Patient=i.Patient,
                    Slot=a.Slot,Phase=i.Phase,Action=i.Action,Evidence=i.Evidence,Completed=row.Completed});
            }
            records.Sort((a,b)=>a.Assignment.CompareTo(b.Assignment));
            return new AssignmentCheckpoint{Format=1,Capacity=_entries.Length,Session=_inbox.Session,
                Through=_sequence,Time=_time,Requests=records.ToArray()};
        }

        public static IncidentAssignments Restore(IncidentInbox facts,int capacity,AssignmentCheckpoint save)
        {
            if(facts==null || save==null || save.Format!=1 || capacity!=save.Capacity || save.Session!=facts.Session ||
               save.Time<0 || save.Through<0 || save.Requests==null || save.Requests.Length>capacity)
                throw new ArgumentException("Inconsistent assignment archive.");
            var next=new IncidentAssignments(facts,capacity){_sequence=save.Through,_time=save.Time};
            var ids=new HashSet<long>();
            var subjects=new HashSet<long>();
            var duties=new HashSet<(long,WitnessAction,long,int)>();
            int index=0;
            foreach(var r in save.Requests)
            {
                WorldIncident item=null;
                for(int k=0;k<facts.Count;k++)if(facts[k].Id==r.Incident){item=facts[k];break;}
                var proposal=new ReactionIntent(facts.Session,r.Witness,r.Incident,r.Revision,r.Intent,r.Since,r.Review,
                    r.Patient,r.Phase,r.Action,r.Evidence,false);
                if(!proposal.RequestsAuthority || r.Assignment<=0 || r.Assignment>save.Through ||
                   r.Slot<0 || r.Intent<1 || r.Witness<=0 || r.Incident<=0 || r.Revision<=0 ||
                   r.Since<0 || r.Since>save.Time || r.Review<=r.Since || r.Patient<0 ||
                   r.Action!=WitnessAction.Rescue && r.Patient!=0 || (uint)r.Phase>(uint)WitnessPhase.Replanning ||
                   !ids.Add(r.Assignment) || !r.Completed && !subjects.Add(r.Witness) ||
                   !duties.Add((r.Incident,r.Action,r.Patient,r.Slot)) ||
                   (item==null ? r.Incident>facts.RetiredThrough || r.Completed : item.Revision<r.Revision))
                    throw new ArgumentException("Invalid service request.");
                next._entries[index++]=new Entry{Completed=r.Completed,
                    Assignment=new ResponseAssignment(next,r.Assignment,proposal,r.Slot)};
            }
            return next;
        }
    }
}
