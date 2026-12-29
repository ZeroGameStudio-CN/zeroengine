using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.AI.Life
{
    public sealed partial class PopulationDirector
    {
        private CivicRules _civic;
        private ResidentIdentity[] _identities;
        private Dictionary<string,OriginRule> _origins;
        private Dictionary<string,TradeRule> _trades;
        private TradeRule[] _openTrades;
        private Dictionary<long,AuthoredResident> _anchors;
        private Dictionary<(int,string),int> _filled;
        private WorkProof _lastWork;
        private LessonProof _lastLesson;
        public string WorldId { get; private set; }
        public string CatalogEdition => _civic?.Edition;
        public long WorldSeed => _seed;
        public long LastWorkReceipt => _lastWork.Number;
        public bool HasIdentities => _identities!=null;

        /// <summary>Create a new world from capacity-checked household templates. Never call this to load a save.
        /// The world namespace isolates bindings and is deliberately absent from random draws.</summary>
        public static PopulationDirector CreateCommunity(long session,string worldId,long seed,
            in PopulationRules rules,IReadOnlyList<LifeRecord> templates,IReadOnlyList<DistrictSupply> supply,
            IReadOnlyList<TravelCorridor> routes,CivicRules catalog,IReadOnlyList<ArrivalWindow> arrivals)
        {
            var world=new PopulationDirector(session,seed,rules,templates,supply,routes);
            world.Attach(worldId,catalog);
            world.InitializeIdentities(arrivals);
            return world;
        }

        private void Attach(string world,CivicRules catalog)
        {
            if(!CivicRules.ValidKey(world) || catalog==null)throw new ArgumentException("Invalid world identity.");
            WorldId=world;
            _civic=catalog.Copy();
            _relations.EnableEvidenceRetention();
            _identities=new ResidentIdentity[_people.Length];
            _origins=new Dictionary<string,OriginRule>(StringComparer.Ordinal);
            _trades=new Dictionary<string,TradeRule>(StringComparer.Ordinal);
            _anchors=new Dictionary<long,AuthoredResident>();
            _filled=new Dictionary<(int,string),int>();
            foreach(var x in _civic.Origins)_origins.Add(x.Key,x);
            foreach(var x in _civic.Trades)_trades.Add(x.Key,x);
            // Keep the same ordered baseline for both training and ordinary recruitment. Rebuild
            // it from the trusted table on restore, never persist a second authoritative list.
            _openTrades=Array.Exists(_civic.Trades,x=>x.ByAppointment)
                ?Array.FindAll(_civic.Trades,x=>!x.ByAppointment):_civic.Trades;
            foreach(var x in _civic.Anchors)
            {
                if(!_index.TryGetValue(x.Person,out int j) || !_people[j].StoryProtected)
                    throw new ArgumentException("Authored role must be explicitly protected.");
                _anchors.Add(x.Person,x);
            }
            for(int i=0;i<_count;i++)
                if(_people[i].StoryProtected && !_anchors.ContainsKey(_people[i].Id))
                    throw new ArgumentException("Missing author policy.");
            BuildEvidence();
        }

        // Field lanes are permanent. A new field or vocabulary retry never advances another draw.
        private ulong Field(long id,uint lane,long ordinal=0) =>
            LifeMath.Sample(unchecked((long)LifeMath.Sample(_seed,0,0,10001)),id,ordinal,lane);
        private int Pick(long id,uint lane,int end,long ordinal=0) => (int)(Field(id,lane,ordinal)%(uint)end);
        private string LookSeed(long id) => Field(id,1).ToString("x16",CultureInfo.InvariantCulture);
        private static int ClampTrait(int value) => Math.Max(0,Math.Min(100,value));

        private void InitializeIdentities(IReadOnlyList<ArrivalWindow> arrivals)
        {
            if (arrivals==null) throw new ArgumentNullException(nameof(arrivals));
            var permits = new Dictionary<(string,int),ArrivalWindow>();
            var left = new Dictionary<string,int>(StringComparer.Ordinal);
            foreach (var o in _civic.Origins) left[o.Key]=o.Permits;
            foreach(var w in arrivals)
            {
                if(w.Origin==null || !_origins.ContainsKey(w.Origin) || !_districts.ContainsKey(w.Destination) ||
                    !permits.TryAdd((w.Origin,w.Destination),w))
                    throw new ArgumentException("Ambiguous arrival.");
            }
            var assigned = new Dictionary<long,OriginRule>();
            var weights = new long[_civic.Origins.Length];
            foreach(int head in _heads)
            {
                var leader=_people[head];
                int group=0;
                bool fixedGroup=false;
                for(int i=head;i>=0;i=_nextKin[i])
                {
                    group++;
                    fixedGroup|=_people[i].StoryProtected;
                }
                var home=Home(leader.District);
                long sum=0;
                for(int k=0;k<weights.Length;k++)
                {
                    var o=_civic.Origins[k];
                    long value=0;
                    if(o==home)value=o.Weight*1000L;
                    else if(!fixedGroup && o.District!=leader.District && o.FirstEra<=_civic.Era && o.LastEra>=_civic.Era &&
                        left[o.Key]>=group && permits.TryGetValue((o.Key,leader.District),out var travel) &&
                        travel.Places>=group && !_supply[_districts[leader.District]].IntakeClosed)
                        value=(long)o.Weight*travel.Opportunity;
                    weights[k]=value;
                    sum+=value;
                }
                long ticket=(long)(Field(leader.Household,2)%(ulong)sum);
                var chosen=home;
                for(int k=0;k<weights.Length;k++)
                {
                    ticket-=weights[k];
                    if(ticket<0){chosen=_civic.Origins[k];break;}
                }
                if(chosen!=home)
                {
                    var key=(chosen.Key,leader.District);
                    var w=permits[key];
                    left[chosen.Key]-=group;
                    permits[key]=new ArrivalWindow(w.Origin,w.Destination,w.Places-group,w.Opportunity);
                }
                assigned.Add(leader.Household,chosen);
            }
            // Reserve author-owned posts before considering a single procedural candidate.
            foreach(var a in _civic.Anchors)
            {
                int i=_index[a.Person];
                var p=_people[i];
                _identities[i]=NewProfile(p,_origins[a.Origin],null,false);
                var info=_identities[i];
                info.AuthoredKey=a.Key;
                info.FullName=a.Name;
                info.FamilyName=info.GivenName=info.AppearanceSeed="";
                info.Primary=a.Occupation;
                info.HistoryStart="authored";
                info.LeftHanded=false;
                info.People="";
                info.Upbringing=info.Culture;
                info.Talent=a.Occupation!="" ? _trades[a.Occupation].Skill : info.Skills[0].Skill;
                for(int k=0;k<info.Skills.Length;k++)
                {
                    info.Skills[k].Base=info.Skills[k].Skill==info.Talent ? p.Skill : 0;
                    info.Skills[k].Aptitude=info.Skills[k].Base;
                }
                if (a.Occupation!="") Occupy(p.District,a.Occupation);
            }
            for(int i=0;i<_count;i++)
            {
                ref var p=ref _people[i];
                if(p.StoryProtected)continue;
                if(p.May(LifePermissions.Age))VaryAge(ref p);
                p.Empathy=ClampTrait(p.Empathy+Pick(p.Id,3,25)-12);
                p.Resolve=ClampTrait(p.Resolve+Pick(p.Id,4,25)-12);
                p.Sociability=ClampTrait(p.Sociability+Pick(p.Id,5,25)-12);
                var origin=assigned[p.Household];
                var parent=p.ParentA==0?null:_identities[_index[p.ParentA]];
                _identities[i]=NewProfile(p,origin,parent,origin.District!=p.District && origin!=Home(p.District));
                // Do not let a random opening draw take a reserved shop.
            }
            foreach(var post in _civic.Posts) StartPost(post);
            for(int i=0;i<_count;i++)
            {
                if(EligibleWorker(_people[i]))FindTrade(i);
            }
            // Authored shared households and co-workers form the initial evidence graph.
            var colleagues=new Dictionary<(int,string),int>();
            for(int i=0;i<_count;i++)
            {
                var p=_people[i];
                var m=_identities[i];
                if(p.StoryProtected || !p.May(LifePermissions.Social))continue;
                if(_nextKin[i]>=0)Introduce(i,_nextKin[i],SocialAct.Conversation);
                if(m.Primary=="")continue;
                var key=(p.District,m.Primary);
                if(colleagues.TryGetValue(key,out int other))Introduce(i,other,SocialAct.Cooperation);
                colleagues[key]=i;
            }
            ValidateDocumentedAges();
            Recount();
            ValidateLinks();
        }

        private OriginRule Home(int district)
        {
            var primary=_origins[_civic.HomeOrigin];
            if(primary.District==district)return primary;
            foreach(var x in _civic.Origins)
                if(x.District==district && x.FirstEra<=_civic.Era && x.LastEra>=_civic.Era)return x;
            return _origins[_civic.HomeOrigin];
        }

        private void Introduce(int i,int j,SocialAct kind)
        {
            if(_people[j].StoryProtected || !_people[j].May(LifePermissions.Social))return;
            Exchange(i,j,kind,35+_people[i].Sociability/4);
            Exchange(j,i,kind,35+_people[j].Sociability/4);
        }

        private void VaryAge(ref LifeRecord p)
        {
            if(_civic.AgeVariationYears==0)return;
            int y=_rules.Year;
            long age=p.AgeDays;
            long lo=age<y*_rules.Youth?0:age<y*_rules.Adult?y*_rules.Youth:
                age<y*_rules.Retirement?y*_rules.Adult:y*_rules.Retirement;
            long hi=age<y*_rules.Youth?y*_rules.Youth:age<y*_rules.Adult?y*_rules.Adult:
                age<y*_rules.Retirement?y*_rules.Retirement:1000000001L;
            int window=_civic.AgeVariationYears*y;
            p.AgeDays=Math.Max(lo,Math.Min(hi-1,age+Pick(p.Id,6,2*window+1)-window));
        }

        private ResidentIdentity NewProfile(in LifeRecord p,OriginRule origin,ResidentIdentity parent,bool visitor)
        {
            long id=p.Id;
            var family=parent!=null && !string.IsNullOrEmpty(parent.FamilyName)
                ?parent.FamilyName:origin.Surnames[Pick(id,7,origin.Surnames.Length)];
            var given=origin.Given[Pick(id,8,origin.Given.Length)];
            int talent=Pick(id,9,_openTrades.Length);
            var skill=_openTrades[talent].Skill;
            int teaching=Pick(p.Household,10,_openTrades.Length);
            var years=(int)Math.Min(70,p.AgeDays/_rules.Year);
            int training=Math.Max(0,years-_rules.Youth);
            var abilities=new List<TradeProgress>();
            for(int i=0;i<_openTrades.Length;i++)
            {
                var job=_openTrades[i];
                if(abilities.Exists(q=>q.Skill==job.Skill))continue;
                int aptitude=ClampTrait(10+Pick(id,11,61,i)+(job.Skill==skill?30:0));
                bool taught=_openTrades[teaching].Skill==job.Skill;
                int start=training==0?0:Math.Min(90,Math.Min(training*6,
                    (taught?p.Skill/2:0)+Pick(id,12,12,i)+aptitude/5+(taught?12:0)+6));
                abilities.Add(new TradeProgress { Skill=job.Skill,Aptitude=aptitude,Base=start });
            }
            return new ResidentIdentity
            {
                Person=id, AuthoredKey="", AppearanceSeed=LookSeed(id), FullName=origin.Name(family,given),
                FamilyName=family, GivenName=given, PreviousName="", Birthplace=origin.Birthplace,
                Origin=origin.Key, Culture=origin.Culture, Language=origin.Language,
                Upbringing=visitor?origin.Culture:Home(p.District).Culture, Visitor=visitor, Talent=skill,
                People=origin.Peoples.Length==0 ? "" : origin.Peoples[Pick(p.Household,16,origin.Peoples.Length)],
                HistoryStart=_civic.HistoryStarts[Pick(p.Household,13,_civic.HistoryStarts.Length)],
                LeftHanded=Pick(id,14,10)==0, InitialResolve=p.Resolve,InitialEmpathy=p.Empathy,
                InitialSociability=p.Sociability, Primary="",Secondary="",LastTrade="",LastWork="",
                LastWorkDay=-1, LastPersonalityDay=-1, Skills=abilities.ToArray()
            };
        }

        private void RegisterChild(in LifeRecord p)
        {
            if(!HasIdentities)return;
            if(_identities.Length<_people.Length)Array.Resize(ref _identities,_people.Length);
            var parent=_identities[_index[p.ParentA]];
            var other=_identities[_index[p.ParentB]];
            parent.ChildrenBorn++;other.ChildrenBorn++;
            var x=NewProfile(p,_origins[parent.Origin],parent,parent.Visitor);
            x.Birthplace=Home(p.District).Birthplace;
            x.Upbringing=Home(p.District).Culture;
            _identities[_index[p.Id]]=x;
        }

        public ResidentIdentity Person(long id)
        {
            if(!HasIdentities || !_index.TryGetValue(id,out int i))throw new ArgumentException("Unknown identity.");
            return _identities[i].Copy();
        }

        public bool HasPerson(long id) => HasIdentities && _index.ContainsKey(id);
        public bool Rename(long id,string name)
        {
            if(!CanEdit(id,out var p) || !CivicRules.Label(name) || name==p.FullName)return false;
            p.PreviousName=p.FullName;
            p.FullName=name;
            return true;
        }

        private bool CanEdit(long id,out ResidentIdentity info)
        {
            info=null;
            if(!HasPerson(id))return false;
            var p=Find(id);
            if(p.StoryProtected || p.Unsettled || p.Travelling || !p.Alive)return false;
            info=_identities[_index[id]];
            return true;
        }

        public bool Marriage(long a,long b,bool firstConsent,bool secondConsent)
        {
            if(!firstConsent || !secondConsent || a==b || !CanEdit(a,out var one) || !CanEdit(b,out var two) ||
                one.Married || two.Married || Find(a).Partner!=b || Find(b).Partner!=a ||
                !Find(a).May(LifePermissions.FamilyGrowth) || !Find(b).May(LifePermissions.FamilyGrowth))return false;
            one.MarriedTo=b;two.MarriedTo=a;
            return true;
        }

        public bool SettleVisitor(long person,bool hasResidence,bool settledTravelAccount)
        {
            if(!hasResidence || !settledTravelAccount || !CanEdit(person,out var p) || !p.Visitor ||
                Day-Find(person).LastMove<_civic.MinHomeDays)return false;
            p.Visitor=false;
            return true;
        }
    }
}
