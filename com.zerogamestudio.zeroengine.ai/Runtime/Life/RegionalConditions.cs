using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>One authoritative revision per region. Values are normalized to 0..1000.
    /// Event names, damage and attendance remain with their sources.</summary>
    [Serializable]
    public struct RegionalConditions
    {
        public long Session,Revision,Since,Cause;
        public int District,Rain,Snow,Heat,Cold,Wind,Haze,Smoke,Flood,Noise,Light;
        public bool OutdoorClosed,Curfew,WaterwayClosed;
        public bool Valid()=>Session>0 && District>0 && Revision>0 && Since>=0 && Since<long.MaxValue-1440 &&
            Cause>0 && (uint)Rain<=1000 && (uint)Snow<=1000 && (uint)Heat<=1000 && (uint)Cold<=1000 &&
            (uint)Wind<=1000 && (uint)Haze<=1000 && (uint)Smoke<=1000 && (uint)Flood<=1000 &&
            (uint)Noise<=1000 && (uint)Light<=1000;
        public int Visibility=>Light*(1000-Math.Max(Haze,Smoke))/10000;
        public int Audibility=>(1000-Math.Max(Noise,Wind/2))/10;
        public int Precipitation=>Math.Max(Rain,Snow*3/5);
        public bool Evacuate=>Flood>=800 || Smoke>=850;
        public bool Hazardous=>Evacuate || Wind>=850;
        public bool TradePermitted=>!OutdoorClosed && !Curfew && !Hazardous;
    }

    public enum ClimateResult { Applied, Duplicate, Conflict, Stale, Future, Invalid, WrongSource, Full }

    /// <summary>Single-writer district facts persist when no part of the district is displayed.
    /// The observer is notified only on a new full state. Settle all elapsed intervals first.</summary>
    public sealed class ClimateDirectory
    {
        private readonly SortedDictionary<int,RegionalConditions> _regions=new SortedDictionary<int,RegionalConditions>();
        private readonly long _session;
        public ClimateDirectory(long session)
        {
            if(session<=0)throw new ArgumentOutOfRangeException(nameof(session));
            _session=session;
        }
        public bool TryGet(int district,out RegionalConditions condition)=>_regions.TryGetValue(district,out condition);
        public ClimateResult Receive(in RegionalConditions fact,long now)
        {
            if(!fact.Valid() || now<0)return ClimateResult.Invalid;
            if(fact.Session!=_session)return ClimateResult.WrongSource;
            if(fact.Since>now)return ClimateResult.Future;
            if(_regions.TryGetValue(fact.District,out var previous))
            {
                if(fact.Revision==previous.Revision)return fact.Equals(previous)?ClimateResult.Duplicate:ClimateResult.Conflict;
                if(fact.Revision<previous.Revision || fact.Since<previous.Since)return ClimateResult.Stale;
            }
            else if(_regions.Count>=256)return ClimateResult.Full;
            _regions[fact.District]=fact;
            return ClimateResult.Applied;
        }
        public RegionalConditions[] Capture()
        {
            var result=new RegionalConditions[_regions.Count];
            _regions.Values.CopyTo(result,0);
            return result;
        }
        public static ClimateDirectory Restore(long session,long now,RegionalConditions[] facts)
        {
            if(facts==null || now<0)throw new ArgumentException("Missing climate data.");
            var result=new ClimateDirectory(session);
            foreach(var fact in facts)
                if(result._regions.ContainsKey(fact.District) || result.Receive(fact,now)!=ClimateResult.Applied)
                    throw new ArgumentException("Invalid climate history.");
            return result;
        }
    }

    /// <summary>Host-provided measurements and permissions, including real hand occupancy and gear.
    /// State such as roof cover is measured on location, never inferred from intent.</summary>
    public struct LocalExposure
    {
        public int Cover,Protection,WorkingHands,WalkMinutes,WaitingMinutes,DelayCost,CargoRisk;
        public int Resolve,Curiosity,Spendable,Quote,Limit;
        public bool OwnsShield,ShieldUsable,ShieldOpen,Indoors,OnVessel,StoryControl,HasWater;
        public bool ShelterOpen,RouteOpen,AtRisk,ReservedDuty,CanLeave,HasHeat,HasMask,CanDelay,CanBuy;
        internal bool Valid()=>(uint)Cover<=1000 && (uint)Protection<=1000 && (uint)WorkingHands<=2 &&
            (uint)WalkMinutes<=1440 && (uint)WaitingMinutes<=1440 && (uint)DelayCost<=100 &&
            (uint)CargoRisk<=100 && (uint)Resolve<=100 && (uint)Curiosity<=100 &&
            Spendable>=0 && Quote>=0 && Limit>=0;

        public int RainExposure(in RegionalConditions region)
        {
            int roof=Indoors?1000:Cover;
            int shield=ShieldOpen && OwnsShield && ShieldUsable && WorkingHands<2?Protection:0;
            return (int)((long)region.Precipitation*(1000-roof)*(1000-shield)/1000000);
        }
    }

    public enum WeatherAction
    {
        Continue, Notice, OpenShield, CloseShield, SeekCover, StaySheltered, SeekSeller, GuardCargo,
        WaitIndoors, ChangeRoute, SlowDown, WarmUp, Drink, Mask, Evacuate, YieldToEmergency, SeekShade
    }

    [Serializable]
    public struct WeatherMemory
    {
        public long Person,Last,Cause,Review,HoldUntil,Since,MoistureBits;
        public int Exposure,Cold,Heat,ColdRate,HeatRate;
        public WeatherAction Action,Pending;
        public double Wetness=>WeatherResponse.Moisture(BitConverter.Int64BitsToDouble(MoistureBits),Exposure,Last-Since);
        public void Validate()
        {
            if(Person<1 || Last<0 || Last>=long.MaxValue-1440 || Cause<0 || Review<0 || HoldUntil<0 ||
               Since<0 || Since>Last || !(BitConverter.Int64BitsToDouble(MoistureBits)>=0 &&
                    BitConverter.Int64BitsToDouble(MoistureBits)<=1) || ColdRate< -100 || ColdRate>100 ||
               HeatRate< -100 || HeatRate>100 || (uint)Exposure>1000 ||
               (uint)Cold>1000 || (uint)Heat>1000 || (uint)Action>(uint)WeatherAction.SeekShade ||
               (uint)Pending>(uint)WeatherAction.SeekShade)
                throw new ArgumentException("Invalid weather memory.");
        }
    }

    public readonly struct WeatherDecision
    {
        public readonly WeatherAction Action;
        public readonly long Revisit;
        public readonly bool SeeksGoods;
        public readonly int MovementPercent;
        public readonly double Wetness;
        internal WeatherDecision(WeatherAction action,long retry,bool seeks,int speed,double wetness)
        {
            Action=action;Revisit=retry;SeeksGoods=seeks;MovementPercent=speed;Wetness=wetness;
        }
    }
}
