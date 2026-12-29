using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>Content supplied by the host. Origin never enters a trait, talent or wage draw.</summary>
    [Serializable]
    public sealed class OriginRule
    {
        public string Key, Birthplace, Culture, Language;
        public string[] Surnames, Given, Peoples;
        public int District, FirstEra, LastEra, Weight, Permits;
        public bool GivenFirst;
        public string Separator;

        internal OriginRule Copy()
        {
            var x = (OriginRule)MemberwiseClone();
            x.Surnames = CivicRules.Words(Surnames);
            x.Given = CivicRules.Words(Given);
            x.Separator = Separator ?? "";
            x.Peoples = Peoples == null || Peoples.Length == 0 ? Array.Empty<string>() : CivicRules.Words(Peoples);
            foreach (string tag in x.Peoples)
                if (!CivicRules.ValidKey(tag)) throw new ArgumentException("Invalid community reference.");
            int maxFamily=0, maxGiven=0;
            foreach (var item in x.Surnames) maxFamily=Math.Max(maxFamily,item.Length);
            foreach (var item in x.Given) maxGiven=Math.Max(maxGiven,item.Length);
            foreach (var c in x.Separator) if (char.IsControl(c)) throw new ArgumentException("Invalid name separator.");
            if (maxFamily+x.Separator.Length+maxGiven>96) throw new ArgumentException("Name too long.");
            if (!CivicRules.ValidKey(Key) || !CivicRules.ValidKey(Birthplace) || !CivicRules.ValidKey(Culture) ||
                !CivicRules.ValidKey(Language) || District < 1 || FirstEra > LastEra || Weight < 1 || Weight > 100000 ||
                Permits < 0 || x.Separator.Length > 3 || x.Separator.IndexOfAny(new[]{'\r','\n','<','>'}) >= 0)
                throw new ArgumentException("Invalid origin rule.");
            return x;
        }

        internal string Name(string family,string given) => GivenFirst ? given + Separator + family : family + Separator + given;
    }

    [Serializable]
    public struct TradeRule
    {
        public string Key, Skill;
        public int Required, Pay, Seats, StartMinute, EndMinute;
        /// <summary>Reserve this trade for authored positions or accepted offers using an existing
        /// skill. It supplies no extra talent draws, training or automatic job offers.</summary>
        public bool ByAppointment;
        public int Duration => (EndMinute-StartMinute+1440)%1440;
        internal void Validate()
        {
            if (!CivicRules.ValidKey(Key) || !CivicRules.ValidKey(Skill) || (uint)Required > 100 ||
                (uint)Pay > 100000 || (uint)Seats > 1000000 || (uint)StartMinute >= 1440 ||
                (uint)EndMinute >= 1440 || Duration < 1 || Duration > 960)
                throw new ArgumentException("Invalid trade.");
        }
    }

    [Serializable]
    public struct AuthoredResident
    {
        public long Person;
        public string Key, Name, Origin, Occupation;
    }

    /// <summary>Capacity already approved by the time, route and lodging owners for opening arrivals.</summary>
    public readonly struct ArrivalWindow
    {
        public readonly string Origin;
        public readonly int Destination, Places, Opportunity;
        public ArrivalWindow(string origin,int destination,int places,int opportunity)
        {
            if (!CivicRules.ValidKey(origin) || destination < 1 || places < 0 || (uint)opportunity > 1000)
                throw new ArgumentException("Invalid arrival window.");
            Origin=origin; Destination=destination; Places=places; Opportunity=opportunity;
        }

        public static ArrivalWindow ForRoute(string origin, int destination, int availableHomes, int seats,
            bool open, int season, int demand, int journeyCost)
        {
            if (availableHomes < 0 || seats < 0 || (uint)season > 1000 || (uint)demand > 1000 || journeyCost < 0)
                throw new ArgumentException("Invalid corridor economics.");
            int capacity = open ? Math.Min(availableHomes, seats) : 0;
            return new ArrivalWindow(origin, destination, capacity, (int)((long)season*demand/(1000L+journeyCost)));
        }
    }

    [Serializable]
    public sealed class CivicRules
    {
        public string Edition, HomeOrigin;
        public int Era, AgeVariationYears;
        public OriginRule[] Origins;
        public TradeRule[] Trades;
        public string[] HistoryStarts;
        public AuthoredResident[] Anchors;
        public OpeningPost[] Posts;
        public FamilyEvidence[] Family;
        public int MinHomeDays, MaxDailyWorkMinutes, SkillHours;

        internal static bool ValidKey(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length>96 || value[0]<'a' || value[0]>'z') return false;
            foreach (char c in value)
                if ((c<'a'||c>'z') && (c<'0'||c>'9') && c!='.' && c!='-' && c!='_') return false;
            return true;
        }

        internal static bool Label(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length>96 || value.Trim()!=value) return false;
            foreach (char c in value) if (char.IsControl(c) || c=='<' || c=='>') return false;
            return true;
        }

        internal static string[] Words(string[] entries)
        {
            if (entries==null || entries.Length<1 || entries.Length>65536) throw new ArgumentException("Missing vocabulary.");
            var result=(string[])entries.Clone();
            Array.Sort(result,StringComparer.Ordinal);
            for(int i=0;i<result.Length;i++)
                if (!Label(result[i]) || i>0 && result[i-1]==result[i])
                    throw new ArgumentException("Invalid or repeated vocabulary.");
            return result;
        }

        internal CivicRules Copy()
        {
            if (!ValidKey(Edition) || (uint)AgeVariationYears>20 ||
                Origins==null || Origins.Length<1 || Origins.Length>128 || Trades==null ||
                Trades.Length<1 || Trades.Length>256 || Anchors==null || Anchors.Length>1000000 ||
                (uint)MinHomeDays>36000 || (uint)MaxDailyWorkMinutes>1440 || (uint)SkillHours>100000)
                throw new ArgumentException("Invalid population catalog.");
            var copy=(CivicRules)MemberwiseClone();
            copy.HistoryStarts=Words(HistoryStarts);
            foreach(var s in copy.HistoryStarts) if (!ValidKey(s)) throw new ArgumentException("Unknown upbringing.");
            copy.Origins=Array.ConvertAll(Origins,rule=>rule?.Copy() ?? throw new ArgumentException("Missing origin."));
            copy.Trades=(TradeRule[])Trades.Clone();
            copy.Anchors=(AuthoredResident[])Anchors.Clone();
            copy.MaxDailyWorkMinutes=MaxDailyWorkMinutes==0 ? 720 : MaxDailyWorkMinutes;
            copy.SkillHours=SkillHours==0 ? 720 : SkillHours;
            Array.Sort(copy.Origins,(x,y)=>string.CompareOrdinal(x.Key,y.Key));
            Array.Sort(copy.Trades,(x,y)=>string.CompareOrdinal(x.Key,y.Key));
            Array.Sort(copy.Anchors,(x,y)=>x.Person.CompareTo(y.Person));
            var places=new HashSet<string>(StringComparer.Ordinal);
            foreach(var x in copy.Origins) if(!places.Add(x.Key))throw new ArgumentException("Duplicate origin.");
            var home=Array.Find(copy.Origins,x=>x.Key==copy.HomeOrigin);
            if(home==null || Era<home.FirstEra || Era>home.LastEra)throw new ArgumentException("Home origin is not available.");
            var jobs=new HashSet<string>(StringComparer.Ordinal);
            foreach(var x in copy.Trades){x.Validate();if(!jobs.Add(x.Key))throw new ArgumentException("Duplicate trade.");}
            foreach(var trade in copy.Trades)
                if(trade.ByAppointment && !Array.Exists(copy.Trades,t=>!t.ByAppointment && t.Skill==trade.Skill))
                    throw new ArgumentException("An appointment needs an existing training skill.");
            copy.Posts=Posts==null ? Array.Empty<OpeningPost>() : (OpeningPost[])Posts.Clone();
            copy.Family=Family==null ? Array.Empty<FamilyEvidence>() : (FamilyEvidence[])Family.Clone();
            Array.Sort(copy.Posts,(x,y)=>x.Person.CompareTo(y.Person));
            Array.Sort(copy.Family,(x,y)=>x.CompareTo(y));
            var actors=new HashSet<string>(StringComparer.Ordinal);
            long last=0;
            for(int i=0;i<copy.Anchors.Length;i++)
            {
                ref var x=ref copy.Anchors[i];
                x.Occupation ??= "";
                if (x.Person<=last || !ValidKey(x.Key) || !actors.Add(x.Key) || !Label(x.Name) ||
                    !places.Contains(x.Origin) || x.Occupation!="" && !jobs.Contains(x.Occupation))
                    throw new ArgumentException("Invalid authored identity.");
                last=x.Person;
            }
            return copy;
        }
    }

    [Serializable]
    public struct TradeProgress
    {
        public string Skill;
        public int Base, Aptitude;
        public long WorkMinutes, StudyMinutes, Mentor;
        public int Value(int hours)
        {
            if (hours<=0)throw new ArgumentOutOfRangeException(nameof(hours));
            double growth=(.5+Aptitude*.01)*(WorkMinutes+.8*StudyMinutes)/(hours*60d);
            return Base+(int)Math.Floor((100-Base)*(1-Math.Exp(-growth)));
        }
    }

    [Serializable]
    public sealed class ResidentIdentity
    {
        public long Person, MarriedTo, MovedOn, LastTradeDay, LastWorkDay, LastPersonalityDay;
        public string AuthoredKey, AppearanceSeed, FullName, FamilyName, GivenName, PreviousName;
        public string Birthplace, Origin, Culture, Upbringing, People, Language, HistoryStart, Talent;
        public string Primary, Secondary, LastTrade, LastWork;
        public TradeProgress[] Skills;
        public bool Visitor, LeftHanded;
        public int ChildrenBorn, Relocations, CareerChanges, LastMinutes, OtherMinutes;
        public int InitialResolve, InitialEmpathy, InitialSociability, StudyMinutesToday;
        public long LastStudyDay=-1;
        public string LastLesson="";
        public bool Married => MarriedTo!=0;
        public bool Authored => !string.IsNullOrEmpty(AuthoredKey);

        internal ResidentIdentity Copy()
        {
            if(Skills==null)throw new ArgumentException("Missing skill history.");
            var result=(ResidentIdentity)MemberwiseClone();
            result.Skills=(TradeProgress[])Skills.Clone();
            return result;
        }
    }

    public enum WorkStatus { Applied, Replay, Stale, Conflict, Invalid }

    /// <summary>A confirmed labor receipt. Receiving old wages cannot be turned into a shift.</summary>
    [Serializable]
    public struct WorkProof
    {
        public long Number, Person, Day;
        public string Trade;
        public int Minutes;
        public WorkProof(long number,long person,long day,string trade,int minutes)
        {
            Number=number;Person=person;Day=day;Trade=trade;Minutes=minutes;
        }
    }

    [Serializable]
    public sealed class CommunitySnapshot
    {
        public int Format;
        public string World;
        public CivicRules Rules;
        public ResidentIdentity[] Profiles;
        public WorkProof LastWork;
        public LessonProof LastLesson;
    }
}
