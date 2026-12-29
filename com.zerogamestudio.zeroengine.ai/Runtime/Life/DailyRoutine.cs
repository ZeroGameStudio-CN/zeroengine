using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>Rates per game minute and relief per confirmed portion. Values are scenario tuning.</summary>
    [Serializable]
    public struct RoutinePolicy
    {
        public NeedRates Awake, Sleeping;
        public int HungerPerMeal, ThirstPerDrink, PressurePerDrink, DigestionDelay, SleepRelief;
        public int PrivacyMinutes, WashMinutes, MealMinutes, Relief;
        public void Validate()
        {
            if(HungerPerMeal<1 || HungerPerMeal>1000 || ThirstPerDrink<1 || ThirstPerDrink>1000 ||
               (uint)PressurePerDrink>1000 || DigestionDelay<1 || DigestionDelay>1440 ||
               SleepRelief<1 || SleepRelief>1000 || PrivacyMinutes<1 || PrivacyMinutes>120 ||
               WashMinutes<1 || WashMinutes>120 || MealMinutes<1 || MealMinutes>120 || Relief<1 || Relief>1000 ||
               !Valid(Awake) || !Valid(Sleeping))
                throw new ArgumentException("Invalid routine policy.");
        }

        private static bool Valid(NeedRates r)=>
            (uint)r.Hunger<=100 && (uint)r.Thirst<=100 && (uint)r.Privacy<=100 &&
            (uint)r.Hygiene<=100 && r.Fatigue>=-100 && r.Fatigue<=100 &&
            r.Company>=-100 && r.Company<=100 && r.Leisure>=-100 && r.Leisure<=100;
    }

    public static class DailyRoutine
    {
        public static void ApplyPortions(ResidentNeeds needs,in RoutinePolicy policy,int meals,int drinks)
        {
            if(needs==null || (uint)meals>64 || (uint)drinks>64)throw new ArgumentException("Invalid rations.");
            if(meals+drinks==0)return;
            needs.Consume(Math.Min(1000,policy.HungerPerMeal*meals),Math.Min(1000,policy.ThirstPerDrink*drinks),
                Math.Min(1000,policy.PressurePerDrink*drinks),policy.DigestionDelay);
        }

        public static int Urgency(in ResidentNeedState x,RoutineNeed need)
        {
            switch(need)
            {
                case RoutineNeed.Meal:return x.Hunger;
                case RoutineNeed.Drink:return x.Thirst;
                case RoutineNeed.Privacy:return x.Privacy;
                case RoutineNeed.Hygiene:return x.Hygiene;
                case RoutineNeed.Rest:return x.Fatigue;
                case RoutineNeed.Company:return x.Company;
                case RoutineNeed.Leisure:return x.Leisure;
                default:return 0;
            }
        }

        /// <summary>Bounded utility search. Imminent physical needs and contractual deadlines dominate
        /// ordinary preferences. Price, idle time and total travel have explicit costs. Never spends.</summary>
        public static bool Choose(in ResidentNeedState x,IReadOnlyList<ActivityOffer> choices,int budget,
            long nextObligation,out ActivityOffer best)
        {
            best=default;
            if(budget<0 || choices==null || choices.Count>64 || x.Time<0 || nextObligation<x.Time)
                throw new ArgumentException("Invalid daily plan.");
            long score=long.MinValue;
            for(int i=0;i<choices.Count;i++)
            {
                var op=choices[i];
                for(int j=0;j<i;j++)if(choices[j].Id==op.Id)throw new ArgumentException("Duplicate activity.");
                if(op.Duration<1 || !op.TrySchedule(x.Time,nextObligation,budget,out var step))continue;
                int need=Urgency(x,op.Need);
                long slack=op.End-step.Finish;
                long wait=step.Start-x.Time;
                bool urgent=need>=850 && (op.Need==RoutineNeed.Privacy || op.Need==RoutineNeed.Meal ||
                    op.Need==RoutineNeed.Drink || op.Need==RoutineNeed.Rest);
                long value=(urgent?2000000:0)+(long)need*need+Math.Min(1000000L,Math.Max(-1000000L,op.Preference*1000L))
                    + Math.Max(0,60-slack)*5000 - 250L*op.Duration - Math.Min(wait,1440)*500
                    - 80000L*op.Price/Math.Max(1,budget);
                if(value<score || value==score && best.Id<=op.Id)continue;
                score=value;best=op;
            }
            return best.Duration>0;
        }

        /// <summary>A compact, chronological leisure, privacy and rest update for a day already settled off screen.
        /// All intake is limited by the supplied receipts. The host owns the shared facility schedule.</summary>
        public static void Background(ResidentNeeds needs,in RoutinePolicy law,long startMinute,
            in LivingReceipt served,int offset,bool toilet,bool wash)
        {
            if(needs==null || startMinute<0 || (uint)offset>90 || served.Person<=0 ||
                (uint)served.Meals>64 || (uint)served.Water>64)throw new ArgumentException("Invalid daily record.");
            var sleep=served.HasShelter?law.Sleeping:law.Awake;
            needs.Advance(startMinute+300+offset,sleep);
            needs.Advance(startMinute+660+offset,law.Awake);
            ApplyPortions(needs,law,served.Meals/2,served.Water/2);
            needs.Advance(startMinute+1080+offset,law.Awake);
            ApplyPortions(needs,law,served.Meals-served.Meals/2,served.Water-served.Water/2);
            needs.Advance(startMinute+1260+offset,law.Awake);
            if(toilet)needs.Complete(RoutineNeed.Privacy,law.Relief);
            if(wash)needs.Complete(RoutineNeed.Hygiene,law.Relief);
            needs.Advance(startMinute+1440,sleep);
        }
    }
}
