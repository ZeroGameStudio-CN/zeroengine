using System;
using System.Globalization;

namespace ZeroEngine.AI.Life
{
    /// <summary>Optional presentation boundary. The sink owns resources and can report quality,
    /// never employment, ownership, movement, identity assignment or action completion.</summary>
    public interface IResidentViewPort
    {
        void Present(ViewSnapshot snapshot);
        void Release(ViewRelease release);
    }

    public enum ViewRead { Accepted, Replay, Stale, Conflict, Invalid, Incompatible, Closed }

    /// <summary>Use one reader per issued lease. Discard it on unbind. Waiting asynchronous jobs
    /// check IsCurrent again at completion, including after a release or a scene change.</summary>
    public sealed class PresentationReader
    {
        private readonly ViewPerson _key;
        private readonly string _lease;
        private string _stable,_body;
        private int _through;
        private bool _closed;
        public bool IsCurrent(ViewPerson key,ViewTicket ticket)=>
            !_closed && _through>0 && _key.Equals(key) && ticket.lease==_lease && ticket.sequence==_through;

        public PresentationReader(ViewPerson key,string lease)
        {
            if(!key.Valid() || !CivicRules.ValidKey(lease))throw new ArgumentException("Invalid binding.");
            _key=key;_lease=lease;
        }

        public ViewRead Read(ViewMessage value)
        {
            if(value==null)return ViewRead.Invalid;
            if(value.protocol!="npc.presentation" || value.version!="0.1")return ViewRead.Incompatible;
            if(!value.person.Equals(_key) || value.binding.lease!=_lease)return ViewRead.Stale;
            var s=value as ViewSnapshot;
            var r=value as ViewRelease;
            if(s!=null ? !s.IsValid() : r==null || !r.IsValid())return ViewRead.Invalid;
            if(_closed)return r!=null && value.binding.sequence==_through && r.reason==_body
                ? ViewRead.Replay:ViewRead.Closed;
            if(value.binding.sequence<_through)return ViewRead.Stale;
            if(s!=null && _stable!=null && _stable!=s.StableKey())return ViewRead.Conflict;
            var content=s!=null?s.ContentKey():r.reason;
            if(value.binding.sequence==_through)return s!=null && _body==content?ViewRead.Replay:ViewRead.Conflict;
            _through=value.binding.sequence;
            _body=content;
            if(s!=null)_stable=s.StableKey();
            else _closed=true;
            return ViewRead.Accepted;
        }
    }

    public sealed class PresentationSession
    {
        private readonly PopulationDirector _world;
        private readonly string _epoch;
        private long _issued;
        // The host supplies a new epoch after any session switch, including loading an earlier save.
        public PresentationSession(PopulationDirector world,string epoch)
        {
            if(world==null || !world.HasIdentities || !CivicRules.ValidKey(epoch) || epoch.Length>75)
                throw new ArgumentException("Expected an active community and view epoch.");
            _world=world;_epoch=epoch;
        }
        public PresentationBinding Bind(long person)
        {
            if(!_world.HasPerson(person) || !_world.Find(person).Alive || _issued==long.MaxValue)
                throw new InvalidOperationException("No live person to bind.");
            return new PresentationBinding(_world,person,_epoch+"."+(++_issued).ToString(CultureInfo.InvariantCulture));
        }
    }

    public sealed class PresentationBinding
    {
        private readonly PopulationDirector _world;
        private readonly long _person;
        private string _last;
        private int _sequence;
        public ViewPerson Person { get; }
        public string Lease { get; }
        public bool Closed { get; private set; }
        public string Quality { get; private set; }
        public string Detail { get; private set; }
        public int Sequence=>_sequence;

        internal PresentationBinding(PopulationDirector world,long id,string lease)
        {
            _world=world;_person=id;Lease=lease;Person=new ViewPerson(world.WorldId,id);
        }

        /// <summary>Request only on a semantic edge. Unchanged content retains the same sequence,
        /// so a retry or a full refresh of the same view is harmless.</summary>
        public ViewSnapshot Read(in ViewAction action,string resources="unstated",bool revealAge=false,
            bool revealCulture=false,string[] visible=null)
        {
            if(Closed || _sequence>=int.MaxValue-1 || !_world.Find(_person).Alive)
                throw new InvalidOperationException("Release and acquire a valid binding.");
            var msg=_world.Project(_person,action,resources,revealAge,revealCulture,visible);
            msg.Stamp(Person,new ViewTicket{lease=Lease,sequence=_sequence+1},"snapshot");
            if(!msg.IsValid())throw new ArgumentException("Invalid semantic update.");
            var content=msg.ContentKey();
            if(content!=_last)
            {
                _last=content;_sequence++;
                Quality=Detail=null;
            }
            msg.binding.sequence=_sequence;
            return msg;
        }

        public bool Deliver(IResidentViewPort port,in ViewAction action,string resources="unstated",
            bool revealAge=false,bool revealCulture=false,string[] visible=null,bool force=false)
        {
            if(port==null)throw new ArgumentNullException(nameof(port));
            int was=_sequence;
            var v=Read(action,resources,revealAge,revealCulture,visible);
            if(!force && was==_sequence)return false;
            port.Present(v);
            return true;
        }

        public ViewRelease Release(string reason)
        {
            if(Closed)throw new InvalidOperationException("Already released.");
            var v=new ViewRelease {reason=reason};
            v.Stamp(Person,new ViewTicket{lease=Lease,sequence=_sequence+1},"release");
            if(!v.IsValid())throw new ArgumentException("Invalid release reason.");
            _sequence++;Closed=true;Quality=Detail=null;
            return v;
        }

        public bool Observe(ViewFeedback feedback)
        {
            if(feedback==null || !feedback.IsValid() || feedback.binding.lease!=Lease ||
                feedback.binding.sequence!=_sequence || !feedback.person.Equals(Person) ||
                (feedback.status=="released")!=Closed)return false;
            Quality=feedback.status;Detail=feedback.reason;
            return true;
        }
    }

    public sealed partial class PopulationDirector
    {
        internal ViewSnapshot Project(long person,ViewAction input,string band,bool showAge,bool showCulture,string[] traits)
        {
            int i=_index[person];
            var p=_people[i];var x=_identities[i];
            var stage=p.Stage(_rules);
            bool bound=x.Primary!="";
            if(input.workingAs!=null && (!CanWork(p) || p.Unsettled ||
                (input.workingAs!=x.Primary && input.workingAs!=x.Secondary)))
                throw new ArgumentException("No active occupation.");
            var status=bound?"engaged":stage==LifeStage.Elder?"retired":
                stage==LifeStage.Child?"dependent":stage==LifeStage.Youth?
                (x.LastStudyDay<0?"dependent":"apprentice"):x.Authored?"other":"between_jobs";
            var contexts=showCulture ? x.Culture==x.Upbringing?new[]{x.Culture}:new[]{x.Culture,x.Upbringing}
                :Array.Empty<string>();
            input.hands=(ViewGrip[])input.hands?.Clone();
            input.conditions=(string[])input.conditions?.Clone();
            return new ViewSnapshot
            {
                identity=new ViewIdentity {
                    source=x.Authored?"authored":"generated", appearanceSeed=x.Authored?null:x.AppearanceSeed,
                    authoredCharacter=x.Authored?x.AuthoredKey:null, coreTags=x.Authored?Array.Empty<string>():
                        new[]{x.LeftHanded?"hand.left_dominant":"hand.right_dominant"}
                },
                life=new ViewLife {
                    ageStage=stage.ToString(),ageYears=showAge?(int?)(p.AgeDays/_rules.Year):null,
                    residency=p.Travelling?"in_transit":x.Visitor?"visitor":"resident",
                    resourceBand=band,culturalContexts=contexts,
                    visibleTraits=traits==null?Array.Empty<string>():(string[])traits.Clone(),
                    occupations=new ViewOccupations {
                        status=status,primary=bound?x.Primary:null,
                        others=x.Secondary==""?Array.Empty<string>():new[]{x.Secondary}
                    }
                },
                action=input
            };
        }
    }
}
