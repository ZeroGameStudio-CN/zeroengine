using System;

namespace ZeroEngine.AI.Life
{
    [Flags]
    public enum PopulationPressure
    {
        None = 0, ScarceBeds = 1, FoodShortage = 2, WaterShortage = 4, CareQueue = 8,
        JobShortage = 16, VacantPosts = 32, AgeImbalance = 64, IntakePaused = 128,
        RosterFull = 256, PendingArrivals = 512
    }

    /// <summary>Read-only planning information. A recruitment allowance is not an arriving resident.</summary>
    public readonly struct DistrictOutlook
    {
        public readonly int District, Projected, HousingGap, MealGap, WaterGap, JobGap, CareGap, Recruitable;
        public readonly int ScheduledBirths, UpcomingRetirements, UpcomingWorkers;
        public readonly double ExpectedIllness, NaturalExposure;
        public readonly PopulationPressure Pressure;

        internal DistrictOutlook(in DistrictCensus census, in DistrictSupply supply, in PopulationRules rules,
            int retiring, int workers, int family, double illness, double mortality, bool rosterFull)
        {
            District = census.Id;
            Projected = census.Residents + census.ReservedArrivals + census.ReservedBirths - census.Departing;
            // Outsiders still occupy their original unit until the crossing is confirmed.
            int physical = census.Residents + census.ReservedArrivals + census.ReservedBirths;
            HousingGap = Math.Max(0, physical - supply.Beds);
            MealGap = Math.Max(0, physical * rules.MealsPerDay - supply.Meals);
            WaterGap = Math.Max(0, physical * rules.WaterPerDay - supply.Water);
            JobGap = Math.Max(0, census.Workers + census.Jobless - supply.Jobs);
            CareGap = Math.Max(0, census.Ill - supply.CareSlots);
            Recruitable = supply.IntakeClosed || census.Vacancies == 0 ? 0 :
                Math.Max(0, Math.Min((int)census.OfferCredit, Math.Min(census.FreeBeds, census.Target - physical)));
            ScheduledBirths = family;
            UpcomingRetirements = retiring;
            UpcomingWorkers = workers;
            ExpectedIllness = illness;
            NaturalExposure = mortality;
            var mask = PopulationPressure.None;
            if (HousingGap > 0) mask |= PopulationPressure.ScarceBeds;
            if (MealGap > 0) mask |= PopulationPressure.FoodShortage;
            if (WaterGap > 0) mask |= PopulationPressure.WaterShortage;
            if (CareGap > 0) mask |= PopulationPressure.CareQueue;
            if (JobGap > 0) mask |= PopulationPressure.JobShortage;
            if (census.Vacancies > 0) mask |= PopulationPressure.VacantPosts;
            if (retiring > workers && census.Children + census.Youths < census.Elders) mask |= PopulationPressure.AgeImbalance;
            if (supply.IntakeClosed) mask |= PopulationPressure.IntakePaused;
            if (rosterFull) mask |= PopulationPressure.RosterFull;
            if (census.ReservedArrivals > 0) mask |= PopulationPressure.PendingArrivals;
            Pressure = mask;
        }
    }

    public sealed partial class PopulationDirector
    {
        /// <summary>Expected counts at today's exposure over the requested horizon, conditional on unchanged
        /// inputs. Never sample the random stream or turn forecasts into scheduled deaths.</summary>
        public DistrictOutlook Inspect(int district, int horizonDays)
        {
            if (horizonDays < 1 || horizonDays > _rules.Year * 5)
                throw new ArgumentOutOfRangeException(nameof(horizonDays));
            int zone = _districts[district];
            var supply = _supply[zone];
            var c = _census[zone];
            int retiring = 0, newWorkers = 0, family = 0, allocated = _count;
            double illness = 0, natural = 0;
            for (int j = 0; j < _census.Length; ++j) allocated += _census[j].ReservedBirths;
            for (int i = 0; i < _count; ++i)
            {
                ref var p = ref _people[i];
                if (!p.Alive || p.District != district || p.Travelling) continue;
                if (p.ChildDue > 0 && p.ChildDue <= Day + horizonDays) family++;
                if (p.May(LifePermissions.Age | LifePermissions.Work) && !p.StoryProtected)
                {
                    long then = (p.AgeDays + horizonDays) / _rules.Year;
                    if (p.Stage(_rules) == LifeStage.WorkingAge && then >= _rules.Retirement) retiring++;
                    if (p.AgeDays / _rules.Year < _rules.Adult && then >= _rules.Adult) newWorkers++;
                }
                if (p.May(LifePermissions.Illness) && p.Health == Wellbeing.Well)
                {
                    double rate = _rules.IllnessPerYear * (1 + 2.4 * p.Strain) * (p.Stage(_rules) == LifeStage.Elder ? 1.4 : 1);
                    illness += LifeMath.Chance(rate, horizonDays, _rules.Year);
                }
                if (p.May(LifePermissions.Mortality) && !p.StoryProtected && CanRelease(i, out _))
                {
                    double care = c.Ill == 0 ? 0 : Math.Min(1, (double)supply.CareSlots / c.Ill);
                    natural += care * LifeMath.Chance(LifeMath.NaturalHazard(_rules, p, true), horizonDays, _rules.Year) +
                        (1 - care) * LifeMath.Chance(LifeMath.NaturalHazard(_rules, p, false), horizonDays, _rules.Year);
                }
            }
            return new DistrictOutlook(c, supply, _rules, retiring, newWorkers, family, illness, natural,
                allocated >= _rules.RosterLimit);
        }

        /// <summary>Map only personally recognisable relationships to a threat judgement.
        /// The caller owns identification, line of sight and all action authorisations.</summary>
        public WitnessOptions KnownPeople(long witness, WorldIncident incident, bool identified)
        {
            if (!identified || incident == null || incident.Session != Session || !_index.TryGetValue(witness, out int index) ||
                !_people[index].Alive || _people[index].Travelling || _people[index].District != incident.Region ||
                incident.Involves(witness))
                return WitnessOptions.None;
            var result = WitnessOptions.None;
            for (int i = 0; i < incident.ParticipantCount; i++)
            {
                var p = incident.ParticipantAt(i);
                if (p.Instigator || !_index.TryGetValue(p.Id, out int n) ||
                    !CanMeet(_people[index], _people[n])) continue;
                var bond = Relation(witness, p.Id);
                if (bond.Friend || _people[n].Household == _people[index].Household)
                    result |= WitnessOptions.FriendlyVictim;
            }
            return result;
        }
    }
}
