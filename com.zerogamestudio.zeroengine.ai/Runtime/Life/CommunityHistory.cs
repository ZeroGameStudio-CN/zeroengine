using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    public sealed partial class PopulationDirector
    {
        private void Occupy(int district,string job)
        {
            var key=(district,job);
            _filled.TryGetValue(key,out int count);
            if(count>=_trades[job].Seats)throw new ArgumentException("Too many holders of a post.");
            _filled[key]=count+1;
        }

        private void ReleaseTrades(int index,int district)
        {
            if(!HasIdentities)return;
            var p=_identities[index];
            if(p.Primary!="")
            {
                _filled[(district,p.Primary)]--;
                p.LastTrade=p.Primary;
                p.LastTradeDay=Day;
                p.Primary="";
            }
            if(p.Secondary!=""){_filled[(district,p.Secondary)]--;p.Secondary="";}
        }

        private int Expertise(ResidentIdentity x,string skill)
        {
            foreach(var q in x.Skills)if(q.Skill==skill)return q.Value(_civic.SkillHours);
            return -1;
        }

        private bool CanOffer(in LifeRecord actor,ResidentIdentity x,in TradeRule t)
        {
            _filled.TryGetValue((actor.District,t.Key),out int holders);
            return holders<t.Seats && t.Duration<=_civic.MaxDailyWorkMinutes &&
                Expertise(x,t.Skill)>=t.Required;
        }

        private void FindTrade(int index)
        {
            if(!HasIdentities)return;
            var p=_people[index];
            var x=_identities[index];
            if(!CanWork(p) || p.StoryProtected || p.Unsettled || x.Primary!="")return;
            int best=int.MinValue;
            string winner="";
            for(int j=0;j<_openTrades.Length;j++)
            {
                var t=_openTrades[j];
                if(!CanOffer(p,x,t))continue;
                int score=Expertise(x,t.Skill)*5+Math.Min(100,t.Pay)*2+Pick(p.Id,15,61,j)
                    +(x.Talent==t.Skill?40:0)-t.Duration/8;
                if(score>best){best=score;winner=t.Key;}
            }
            if(winner=="")return;
            x.Primary=winner;
            Occupy(p.District,winner);
        }

        private static bool Compatible(TradeRule a,TradeRule b,int walk,int timeBudget)
        {
            if(walk<0 || walk>720 || a.Duration+b.Duration+2*walk>timeBudget)return false;
            // Check both travel gaps on a repeating calendar, including overnight shifts.
            int gap=(b.StartMinute-a.StartMinute+1440)%1440;
            return gap>=a.Duration+walk && 1440-gap>=b.Duration+walk;
        }

        /// <summary>Called after an offer. No earnings or proficiency are granted by a contract.</summary>
        public bool AcceptTrade(long person,string trade,bool replace,int transferMinutes)
        {
            if(!CanEdit(person,out var x) || string.IsNullOrEmpty(trade) ||
                !_trades.TryGetValue(trade,out var job) || x.Primary==trade || transferMinutes<0)return false;
            var p=Find(person);
            if(!CanWork(p))return false;
            bool promotion=x.Secondary==trade;
            if(!promotion && !CanOffer(p,x,job))return false;
            if(!replace)
            {
                if(x.Primary=="" || x.Secondary!="" ||
                   !Compatible(_trades[x.Primary],job,transferMinutes,_civic.MaxDailyWorkMinutes))return false;
                x.Secondary=trade;
                Occupy(p.District,trade);
                return true;
            }
            if(x.Primary!="")
            {
                if(!promotion && x.Secondary!="" &&
                    !Compatible(job,_trades[x.Secondary],transferMinutes,_civic.MaxDailyWorkMinutes))return false;
                x.LastTrade=x.Primary;
                x.LastTradeDay=Day;
                x.CareerChanges++;
                _filled[(p.District,x.Primary)]--;
            }
            if(promotion)x.Secondary="";
            else Occupy(p.District,trade);
            x.Primary=trade;
            return true;
        }

        public WorkStatus ConfirmWork(in WorkProof proof)
        {
            if(!HasIdentities || proof.Number<=0 || proof.Number>long.MaxValue/2)return WorkStatus.Invalid;
            if(proof.Number==_lastWork.Number)return proof.Equals(_lastWork)?WorkStatus.Replay:WorkStatus.Conflict;
            if(proof.Number<_lastWork.Number)return WorkStatus.Stale;
            if(proof.Number!=_lastWork.Number+1 || proof.Day!=Day || proof.Minutes<1 ||
                !CanEdit(proof.Person,out var x) || string.IsNullOrEmpty(proof.Trade) ||
                proof.Trade!=x.Primary && proof.Trade!=x.Secondary || !CanWork(Find(proof.Person)))
                return WorkStatus.Invalid;
            var slot=_trades[proof.Trade];
            int done=x.LastWorkDay==Day ? x.LastMinutes:0;
            int other=x.LastWorkDay==Day ? x.OtherMinutes:0;
            int lesson=x.LastStudyDay==Day ? x.StudyMinutesToday:0;
            if(proof.Minutes>slot.Duration || done+other+lesson+proof.Minutes>_civic.MaxDailyWorkMinutes ||
                done>0 && (x.LastWork==proof.Trade || other>0))return WorkStatus.Invalid;
            for(int j=0;j<x.Skills.Length;j++)
            {
                ref var progress=ref x.Skills[j];
                if(progress.Skill!=slot.Skill)continue;
                progress.WorkMinutes+=proof.Minutes;
                x.OtherMinutes=done;
                x.LastMinutes=proof.Minutes;
                x.LastWork=proof.Trade;
                x.LastWorkDay=Day;
                _lastWork=proof;
                return WorkStatus.Applied;
            }
            return WorkStatus.Invalid;
        }

        private void PersonalChange(int i,SocialAct act,int strength)
        {
            if(!HasIdentities || _people[i].StoryProtected || strength<40)return;
            var info=_identities[i];
            if(info.LastPersonalityDay>=0 && Day-info.LastPersonalityDay<14)return;
            ref var p=ref _people[i];
            switch(act)
            {
                case SocialAct.Help:
                    p.Empathy=Math.Min(Math.Min(100,info.InitialEmpathy+20),p.Empathy+1);
                    break;
                case SocialAct.Fright:
                    p.Resolve=Math.Max(Math.Max(0,info.InitialResolve-15),p.Resolve-1);
                    break;
                case SocialAct.BrokenPromise:
                    p.Sociability=Math.Max(Math.Max(0,info.InitialSociability-15),p.Sociability-1);
                    break;
                case SocialAct.Reconcile:
                    if(p.Sociability<info.InitialSociability)p.Sociability++;
                    if(p.Resolve<info.InitialResolve)p.Resolve++;
                    break;
                default:return;
            }
            info.LastPersonalityDay=Day;
        }

        private void OnIdentityEvent(PopulationEventType kind,in LifeRecord p,int destination)
        {
            if(!HasIdentities)return;
            if(kind==PopulationEventType.Born)
            {
                RegisterChild(p);
                return;
            }
            int index=_index[p.Id];
            var profile=_identities[index];
            switch(kind)
            {
                case PopulationEventType.BirthdayStage:
                    if(p.Stage(_rules)==LifeStage.WorkingAge)
                    {
                        // Maturity makes learning possible, not a blanket qualification.
                        for(int k=0;k<profile.Skills.Length;k++)
                        {
                            ref var item=ref profile.Skills[k];
                            item.Base=Math.Max(item.Base,item.Aptitude/4);
                        }
                        FindTrade(index);
                    }
                    break;
                case PopulationEventType.Moved:
                    ReleaseTrades(index,p.District);
                    profile.MovedOn=Day;
                    profile.Relocations++;
                    break;
                case PopulationEventType.Retired:
                    ReleaseTrades(index,p.District);
                    break;
                case PopulationEventType.Death:
                    ReleaseTrades(index,p.District);
                    if(profile.Married)
                    {
                        _identities[_index[profile.MarriedTo]].MarriedTo=0;
                        profile.MarriedTo=0;
                    }
                    break;
            }
        }

        private CommunitySnapshot CaptureCommunity()
        {
            if(!HasIdentities)return null;
            var profiles=new ResidentIdentity[_count];
            for(int i=0;i<_count;i++)profiles[i]=_identities[i].Copy();
            return new CommunitySnapshot { Format=1,World=WorldId,Rules=_civic.Copy(),Profiles=profiles,LastWork=_lastWork,LastLesson=_lastLesson };
        }

        private void LoadCommunity(CommunitySnapshot s)
        {
            if(s==null || s.Format!=1 || s.Profiles==null || s.Profiles.Length!=_count ||
                s.LastWork.Number<0 || s.LastWork.Number>long.MaxValue/2)
                throw new ArgumentException("Missing identity data.");
            Attach(s.World,s.Rules);
            var children=new int[_count];
            for(int i=0;i<_count;i++)
            {
                var p=_people[i];
                if(p.BornOn<=0)continue;
                children[_index[p.ParentA]]++;children[_index[p.ParentB]]++;
            }
            foreach(var source in s.Profiles)
            {
                if(source==null || !_index.TryGetValue(source.Person,out int i) || _identities[i]!=null)
                    throw new ArgumentException("Unknown or duplicate identity.");
                var x=source.Copy();
                var p=_people[i];
                x.AuthoredKey??="";
                x.People??="";
                x.LastLesson??="";
                x.AppearanceSeed??="";
                x.Primary??="";
                x.Secondary??="";
                x.LastTrade??="";
                x.LastWork??="";
                x.PreviousName??="";
                if (!CivicRules.Label(x.FullName) || x.Origin==null || !_origins.TryGetValue(x.Origin,out var o) ||
                    o.Culture!=x.Culture || o.Language!=x.Language || !CivicRules.ValidKey(x.Birthplace) ||
                    !CivicRules.ValidKey(x.Upbringing) || !CivicRules.ValidKey(x.HistoryStart) ||
                    x.People!="" && Array.IndexOf(o.Peoples,x.People)<0 ||
                    x.PreviousName!="" && !CivicRules.Label(x.PreviousName) ||
                    x.ChildrenBorn!=children[i] || x.CareerChanges<0 || x.Relocations<0 ||
                    x.MovedOn!=p.LastMove || x.LastTradeDay<0 || x.LastTradeDay>Day ||
                    x.LastWorkDay< -1 || x.LastWorkDay>Day || x.LastPersonalityDay< -1 || x.LastPersonalityDay>Day ||
                    (uint)x.InitialEmpathy>100 || (uint)x.InitialSociability>100 || (uint)x.InitialResolve>100 ||
                    x.LastMinutes<0 || x.OtherMinutes<0 || (long)x.LastMinutes+x.OtherMinutes>_civic.MaxDailyWorkMinutes ||
                    x.LastWorkDay>=0 && (!_trades.ContainsKey(x.LastWork) || x.LastMinutes==0) ||
                    x.LastWorkDay<0 && (x.LastWork!="" || x.LastMinutes!=0 || x.OtherMinutes!=0) ||
                    x.LastTrade!="" && !_trades.ContainsKey(x.LastTrade) ||
                    x.Married && (p.Partner!=x.MarriedTo || !p.Alive))
                    throw new ArgumentException("Invalid identity or history.");
                if(p.StoryProtected)
                {
                    var locked=_anchors[p.Id];
                    if(locked.Key!=x.AuthoredKey || x.FullName!=locked.Name || x.Primary!=locked.Occupation ||
                       x.Secondary!="" || x.Origin!=locked.Origin || x.AppearanceSeed!="" || x.Visitor || x.Married ||
                       x.HistoryStart!="authored" || x.LeftHanded || x.People!="" || x.PreviousName!="" ||
                       x.InitialResolve!=p.Resolve || x.InitialEmpathy!=p.Empathy || x.InitialSociability!=p.Sociability)
                        throw new ArgumentException("Changed authored character.");
                }
                else if(x.Authored || x.AppearanceSeed!=LookSeed(x.Person) || !CivicRules.Label(x.FamilyName) ||
                    !CivicRules.Label(x.GivenName) || Array.IndexOf(_civic.HistoryStarts,x.HistoryStart)<0 ||
                    !EligibleWorker(p) && (x.Primary!="" || x.Secondary!=""))
                    throw new ArgumentException("Invalid generated identity.");
                ValidateLearning(p,x);
                var skills=new HashSet<string>();
                foreach(var area in x.Skills)
                    if(!CivicRules.ValidKey(area.Skill) || !skills.Add(area.Skill) || (uint)area.Base>100 ||
                       (uint)area.Aptitude>100 || area.WorkMinutes<0 ||
                       area.WorkMinutes>(Day+1)*_civic.MaxDailyWorkMinutes)
                        throw new ArgumentException("Invalid proficiency.");
                if(!skills.Contains(x.Talent) || x.Primary=="" && x.Secondary!="")
                    throw new ArgumentException("Missing expertise.");
                foreach(var t in _civic.Trades)
                    if(!skills.Contains(t.Skill))throw new ArgumentException("Missing trade skill.");
                if(x.Primary!="")
                {
                    if(!_trades.ContainsKey(x.Primary))throw new ArgumentException("Unknown occupation.");
                    Occupy(p.District,x.Primary);
                }
                if(x.Secondary!="")
                {
                    if(!_trades.TryGetValue(x.Secondary,out var second) ||
                       !Compatible(_trades[x.Primary],second,0,_civic.MaxDailyWorkMinutes))
                        throw new ArgumentException("Incompatible trades.");
                    Occupy(p.District,x.Secondary);
                }
                _identities[i]=x;
            }
            foreach(var x in s.Profiles)
                if(x.Married && _identities[_index[x.MarriedTo]].MarriedTo!=x.Person)
                    throw new ArgumentException("One-sided marriage.");
            if(s.LastWork.Number>0 && (!_index.TryGetValue(s.LastWork.Person,out int slotIndex) ||
                s.LastWork.Day!=_identities[slotIndex].LastWorkDay ||
                s.LastWork.Trade!=_identities[slotIndex].LastWork || s.LastWork.Minutes!=_identities[slotIndex].LastMinutes))
                throw new ArgumentException("Invalid work cursor.");
            _lastWork=s.LastWork;
            LoadLessons(s.LastLesson);
            ValidateDocumentedAges();
            ValidateLinks();
        }
    }
}
