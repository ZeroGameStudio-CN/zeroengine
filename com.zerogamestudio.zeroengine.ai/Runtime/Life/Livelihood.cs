using System;

namespace ZeroEngine.AI.Life
{
    public readonly struct ShiftOffer
    {
        public readonly bool Open,Reachable,Equipped;
        public readonly int Demand,MinutesToReach,Pay,Exposure,Dependants;
        public ShiftOffer(bool open,bool reachable,bool equipped,int demand,int travel,int pay,int exposure=0,int dependants=0)
        {
            if((uint)demand>100 || (uint)travel>1440 || (uint)pay>100000 || (uint)exposure>100 ||
               (uint)dependants>64)throw new ArgumentException("Invalid shift.");
            Open=open;Reachable=reachable;Equipped=equipped;Demand=demand;MinutesToReach=travel;Pay=pay;
            Exposure=exposure;Dependants=dependants;
        }
    }

    public sealed partial class PopulationDirector
    {
        public string CurrentTrade(long person,bool secondary=false)
        {
            if(!HasPerson(person))throw new ArgumentException("No identity.");
            var x=_identities[_index[person]];
            return secondary?x.Secondary:x.Primary;
        }

        public bool MayAttend(long person,string occupation)
        {
            if(!HasPerson(person) || string.IsNullOrEmpty(occupation))return false;
            var i=_index[person];var x=_identities[i];var p=_people[i];
            if((x.Primary!=occupation && x.Secondary!=occupation) || !CanWork(p) ||
                p.Unsettled || !_trades.TryGetValue(occupation,out var shift))return false;
            int hours=x.LastStudyDay==Day?x.StudyMinutesToday:0;
            if(x.LastWorkDay==Day)
            {
                if(x.LastWork==occupation || x.OtherMinutes>0)return false;
                hours+=x.LastMinutes;
            }
            return hours+shift.Duration<=_civic.MaxDailyWorkMinutes;
        }

        public TradeRule Trade(string key) => _trades[key];

        /// <summary>Use only for mutually exclusive offers. Existing contracts and accepted work
        /// receipts remain authoritative. A forecast choice never earns money or consumes a slot.</summary>
        public string PreferTrade(long person,in ShiftOffer main,in ShiftOffer side,int fatigue)
        {
            if((uint)fatigue>1000 || !HasPerson(person))throw new ArgumentException("Invalid decision.");
            var x=_identities[_index[person]];
            long Value(string key,ShiftOffer offer,bool primary)
            {
                if(string.IsNullOrEmpty(key) || !offer.Open || !offer.Reachable || !offer.Equipped ||
                   !MayAttend(person,key))return long.MinValue;
                var t=_trades[key];
                if(t.Duration+2*offer.MinutesToReach>_civic.MaxDailyWorkMinutes)return long.MinValue;
                int tired=(int)((long)(t.Duration+offer.MinutesToReach)*fatigue/3000);
                int repeat=x.LastWork==key && x.LastWorkDay+1==Day?180:0;
                return 10L*offer.Demand+(8L+2*offer.Dependants)*offer.Pay+2*Expertise(x,t.Skill)
                    -3*offer.MinutesToReach-2*offer.Exposure-tired-repeat+(primary?80:0);
            }
            long a=Value(x.Primary,main,true),b=Value(x.Secondary,side,false);
            return a==long.MinValue && b==long.MinValue?"":b>a?x.Secondary:x.Primary;
        }

        /// <summary>Opening proposal in roster order. The host commits it exactly once into its own
        /// ledger. Protected endowments stay at the authored baseline. No later grant is implied.</summary>
        public int[] AllocateOpening(int perPerson)
        {
            if(!HasIdentities || Day!=0 || perPerson<0 || perPerson>int.MaxValue/16)
                throw new ArgumentException("Invalid opening endowment.");
            var weights=new int[_count];
            long sum=0,total=0;
            for(int i=0;i<_count;i++)
            {
                var p=_people[i];
                if(p.StoryProtected)continue;
                // Training age, household circumstances, skill and actual occupation. Never origin.
                var x=_identities[i];
                int means=18+Pick(p.Household,17,55);
                if(p.Stage(_rules)==LifeStage.WorkingAge || p.Stage(_rules)==LifeStage.Elder)
                    means+=10+(int)Math.Min(35,p.AgeDays/_rules.Year)/2;
                if(x.Primary!="")
                {
                    var job=_trades[x.Primary];
                    means+=Math.Min(20,job.Pay)+Expertise(x,job.Skill)/4;
                }
                weights[i]=means;sum+=means;total+=perPerson;
            }
            long carry=0;
            for(int i=0;i<_count;i++)
            {
                if(weights[i]==0){weights[i]=perPerson;continue;}
                long amount=checked(weights[i]*total+carry);
                weights[i]=checked((int)(amount/sum));
                carry=amount%sum;
            }
            if(carry!=0)throw new InvalidOperationException("Opening cash did not balance.");
            return weights;
        }
    }
}
