using System;

namespace ZeroEngine.AI.Life
{
    [Flags]
    public enum LifePermissions
    {
        None = 0, Age = 1, Illness = 2, Mortality = 4, Travel = 8,
        FamilyGrowth = 16, IndependentHome = 32, Work = 64, Social = 128,
        Ordinary = Age | Illness | Mortality | Travel | FamilyGrowth | IndependentHome | Work | Social
    }

    public enum LifeStage { Child, Youth, WorkingAge, Elder }
    public enum Wellbeing { Well, Ill, Convalescing, Deceased }
    public enum PopulationEventType
    {
        Illness, Recovery, ReturnToHealth, Death, Born, ExpectedChild, HouseholdFormed, Worker,
        Retired, BirthdayStage, PlannedMove, Moved, DepartureDeferred, LostOpportunity, CaregiverChanged
    }

    /// <summary>Game tuning. All hazards are per game year, unless the property names a different time base.
    /// Capacity influences offers, never a resident's mortality as a population correction.</summary>
    [Serializable]
    public struct PopulationRules
    {
        public int Year, Youth, Adult, Retirement, LastParentAge, GrowthWait, GrowthCooldown, LinkReviewDays;
        public int HistoryLimit, RosterLimit, SocialLimit, MealsPerDay, WaterPerDay, MinimumResidence, FamilyLimit;
        public int MoveCooldown, NewHouseholdDelay, ConvalescenceDays, AnnualMeetings;
        public double BackgroundMortality, ElderMortalityAt65, DoublingYears, IllnessPerYear, RecoveryDays;
        public double GrowthPerYear, LeavingPerYear, TargetOccupancy, WorkingShare, Margin, SmoothingDays, ResponseDays;
        public double ScarcityStress, FormationPerYear;

        public static PopulationRules Default => new PopulationRules
        {
            Year = 360, Youth = 12, Adult = 18, Retirement = 65, LastParentAge = 43,
            GrowthWait = 260, GrowthCooldown = 720, LinkReviewDays = 7,
            HistoryLimit = 512, RosterLimit = 4096, SocialLimit = 16384, MealsPerDay = 2, WaterPerDay = 4,
            MinimumResidence = 90, MoveCooldown = 360, NewHouseholdDelay = 90, FamilyLimit = 8,
            ConvalescenceDays = 5, AnnualMeetings = 24,
            BackgroundMortality = .0009, ElderMortalityAt65 = .024, DoublingYears = 8,
            IllnessPerYear = .70, RecoveryDays = 8.5, GrowthPerYear = .25, LeavingPerYear = .38,
            TargetOccupancy = .95, WorkingShare = .56, Margin = .025, SmoothingDays = 24, ResponseDays = 140,
            ScarcityStress = .85, FormationPerYear = .55
        };

        internal void Validate()
        {
            if (Year < 30 || Year > 10000 || Youth < 1 || Adult <= Youth || Retirement <= Adult ||
                Retirement > 200 || LastParentAge <= Adult || LastParentAge > Retirement || GrowthWait <= 0 ||
                GrowthCooldown < 0 || LinkReviewDays < 1 || LinkReviewDays > Year || HistoryLimit < 1 || HistoryLimit > 200000 ||
                RosterLimit < 1 || RosterLimit > 1000000 || SocialLimit < 1 || SocialLimit > 1000000 ||
                MealsPerDay < 1 || MealsPerDay > 64 || WaterPerDay < 1 || WaterPerDay > 64 || MinimumResidence < 0 ||
                MoveCooldown < 1 || NewHouseholdDelay < 0 || FamilyLimit < 2 || FamilyLimit > 64 ||
                ConvalescenceDays < 1 || AnnualMeetings < 0 || AnnualMeetings > Year ||
                !Rate(BackgroundMortality) || !Rate(ElderMortalityAt65) || !(DoublingYears >= 1 && DoublingYears <= 500) ||
                !Rate(IllnessPerYear) || !(RecoveryDays >= 1 && RecoveryDays <= 10000) ||
                !Rate(GrowthPerYear) || !Rate(LeavingPerYear) || !(TargetOccupancy > 0 && TargetOccupancy <= 1) ||
                !(WorkingShare >= .05 && WorkingShare <= 1) || !(Margin >= 0 && Margin < .5) ||
                !(SmoothingDays >= 1 && SmoothingDays <= 100000) || !(ResponseDays >= 1 && ResponseDays <= 100000) ||
                !(ScarcityStress >= 0 && ScarcityStress <= 4) || !Rate(FormationPerYear))
                throw new ArgumentException("Invalid population policy.");
        }

        private static bool Rate(double x) => x >= 0 && x <= 100;
    }

    [Serializable]
    public struct LifeRecord
    {
        public long Id, Household, AgeDays, ParentA, ParentB, Partner, Guardian, LastPeer, BornOn;
        public int OriginDistrict;
        public int District, Skill, Resolve, Empathy, Sociability;
        public LifePermissions Permissions;
        public bool StoryProtected, Unsettled, HasJob, Sheltered;
        public Wellbeing Health;
        public long IllSince, WellAt, DiedOn, LastGrowth, ChildDue, LastChange, EmployedDays;
        public long DestinationDue, LastMove;
        public int Destination;
        public double Strain, Unemployment;

        public bool Alive => Health != Wellbeing.Deceased;
        public bool Travelling => Destination != 0;
        public bool May(LifePermissions right) => (Permissions & right) == right;
        public LifeStage Stage(in PopulationRules rules)
        {
            long years = AgeDays / rules.Year;
            return years < rules.Youth ? LifeStage.Child : years < rules.Adult ? LifeStage.Youth :
                years < rules.Retirement ? LifeStage.WorkingAge : LifeStage.Elder;
        }
    }

    /// <summary>Daily quantities actually available in the district. A full day's food and water
    /// represent the capacity of existing providers, not money created by the director.</summary>
    [Serializable]
    public struct DistrictSupply
    {
        public int Id, Beds, Jobs, Meals, Water, CareSlots, Safety, PayIndex;
        public bool IntakeClosed, ReceiptsRequired;

        internal void Validate()
        {
            if (Id < 1 || Beds < 0 || Jobs < 0 || Meals < 0 || Water < 0 || CareSlots < 0 ||
                (uint)Safety > 100 || (uint)PayIndex > 100 || Beds > 10000000 || Jobs > 10000000)
                throw new ArgumentException("Invalid district capacity.");
        }
    }

    [Serializable]
    public struct TravelCorridor
    {
        public int From, To, Days, SeatsPerReview, Hardship;
        public bool Open;
    }

    /// <summary>Optional actual receipts from the host. Never substitute forecast food, wages or care
    /// for absent receipts in receipt mode. One row per living resident, including those travelling.</summary>
    [Serializable]
    public struct LivingReceipt
    {
        public long Person;
        public int Meals, Water;
        public bool Worked, HasShelter, ReceivedCare;
    }

    [Serializable]
    public struct DistrictCensus
    {
        public int Id, Residents, Children, Youths, WorkingAge, Elders, Workers, Jobless, Ill, Recovering;
        public int ReservedArrivals, Departing, ReservedBirths, FreeBeds, Vacancies, Capacity, Target;
        public long ConfirmedShifts, MealsDelivered, WaterDelivered, UnderfedDays, UnhousedDays;
        public int ServedMeals, ServedWater, Treated, Hungry, Unhoused, SeatsPlanned;
        public long Births, Deaths, Arrivals, Departures, NewIllnesses, Recoveries, Retired;
        public double SmoothedGap, OfferCredit, Strain;
    }

    [Serializable]
    public struct PopulationEvent
    {
        public long Number, Day, Person, Other;
        public PopulationEventType Kind;
        public int District, Destination;
    }

    [Serializable]
    public sealed class PopulationSnapshot
    {
        public int Format;
        public long Session, Seed, Day, NextId, Through, InitialResidents;
        public long UnmetGrowth, DeferredDeaths, FullSocialGraph;
        public PopulationRules Rules;
        public LifeRecord[] People;
        public DistrictSupply[] Supply;
        public DistrictCensus[] Census;
        public TravelCorridor[] Routes;
        public PopulationEvent[] Recent;
        public bool DeliveryRequired;
        public long Delivered;
        public PopulationEvent[] Undelivered;
        public SocialSnapshot Social;
        public CommunitySnapshot Community;

        // Only numeric fields and their containing value arrays can be transformed during decoding.
        // The director copies the remaining collections as part of the usual validated restoration.
        internal PopulationSnapshot CopyForReading()
        {
            var copy = (PopulationSnapshot)MemberwiseClone();
            copy.People = (LifeRecord[])People.Clone();
            copy.Census = (DistrictCensus[])Census.Clone();
            copy.Social = new SocialSnapshot
            {
                Time = Social.Time, Format = Social.Format, Last = Social.Last, Capacity = Social.Capacity,
                RetiredWeak = Social.RetiredWeak, RetainEvidence = Social.RetainEvidence,
                Bonds = (SocialBond[])Social.Bonds.Clone()
            };
            return copy;
        }
    }

    public static class LifeMath
    {
        /// <summary>Probability of at least one event over dt at constant nonnegative annual hazard.</summary>
        public static double Chance(double hazard, long days, int year)
        {
            if (!(hazard >= 0 && hazard <= double.MaxValue) || days < 0 || year < 1)
                throw new ArgumentOutOfRangeException(nameof(hazard));
            double x = hazard * days / year;
            if (x >= 37) return 1;
            if (x < .00001) return x * (1 - x * (.5 - x / 6));
            return 1 - Math.Exp(-x);
        }

        // Stream-separated counter samples are stable across input order, camera changes and save boundaries.
        internal static ulong Sample(long seed, long id, long day, uint stream)
        {
            unchecked
            {
                ulong a = (ulong)seed + 0x9E3779B97F4A7C15UL * (ulong)id;
                a ^= (ulong)day * 0xD1B54A32D192ED03UL + stream * 0x94D049BB133111EBUL;
                a = (a ^ (a >> 30)) * 0xBF58476D1CE4E5B9UL;
                a = (a ^ (a >> 27)) * 0x94D049BB133111EBUL;
                return a ^ (a >> 31);
            }
        }

        internal static double Unit(long seed, long id, long day, uint stream) =>
            (Sample(seed, id, day, stream) >> 11) * (1.0 / 9007199254740992.0);

        public static double NaturalHazard(in PopulationRules rules, in LifeRecord person, bool hasCare)
        {
            double years = (double)person.AgeDays / rules.Year;
            double age = rules.ElderMortalityAt65 * Math.Pow(2, Math.Min(32, (years - 65) / rules.DoublingYears));
            double stress = 1 + rules.ScarcityStress * person.Strain;
            double acute = person.Health == Wellbeing.Ill ? hasCare ? 1.25 : 2.2 : 1;
            return (rules.BackgroundMortality + age) * acute * stress;
        }

        public static double Acceptance(double signedScore) => 1 / (1 + Math.Exp(-Math.Max(-40, Math.Min(40, signedScore))));
    }
}
