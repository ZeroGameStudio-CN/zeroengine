using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    public sealed partial class PopulationDirector
    {
        private void ValidateIdentity(in LifeRecord p, bool initial)
        {
            if (p.Id < 1 || p.Household < 1 || !_districts.ContainsKey(p.District) ||
                !_districts.ContainsKey(p.OriginDistrict) || p.BornOn < 0 || p.BornOn > Day ||
                p.BornOn > 0 && (p.ParentA == 0 || p.AgeDays != (p.Alive ? Day : p.DiedOn) - p.BornOn) ||
                initial && (p.OriginDistrict != p.District || p.BornOn != 0) ||
                p.AgeDays < 0 || p.AgeDays > 1000000000L + Day || (uint)p.Health > (uint)Wellbeing.Deceased ||
                (p.Permissions & ~LifePermissions.Ordinary) != 0 || (uint)p.Skill > 100 ||
                (uint)p.Sociability > 100 || (uint)p.Empathy > 100 || (uint)p.Resolve > 100 ||
                !(p.Strain >= 0 && p.Strain <= 1) || !(p.Unemployment >= 0 && p.Unemployment <= 1) ||
                p.Partner < 0 || p.ParentA < 0 || p.ParentB < 0 || p.Guardian < 0 || p.LastPeer < 0 ||
                p.LastChange < 0 || p.LastChange > Day || p.LastMove < 0 || p.LastMove > Day ||
                p.LastGrowth < 0 || p.LastGrowth > Day || p.IllSince < 0 || p.IllSince > Day ||
                p.EmployedDays < 0 || p.EmployedDays > Day || p.ChildDue < 0 || p.DestinationDue < 0 ||
                p.DiedOn < 0 || p.DiedOn > Day || p.WellAt < 0 ||
                p.Alive != (p.DiedOn == 0) || p.HasJob && !CanWork(p) ||
                (p.Health == Wellbeing.Convalescing) != (p.WellAt > Day) ||
                p.Health != Wellbeing.Convalescing && p.WellAt != 0 ||
                p.Health == Wellbeing.Convalescing && p.WellAt > Day + _rules.ConvalescenceDays ||
                p.Health == Wellbeing.Well && p.IllSince != 0 ||
                !p.Alive && (p.StoryProtected || p.ChildDue != 0 || p.Partner != 0 || p.Guardian != 0 ||
                    p.Unsettled || p.Travelling || !p.May(LifePermissions.Mortality)) ||
                p.StoryProtected && (p.Travelling || p.ChildDue > 0) ||
                p.Travelling != (p.DestinationDue != 0) ||
                p.Travelling && (p.Destination == p.District || !_districts.ContainsKey(p.Destination) ||
                    p.DestinationDue <= Day || p.Unsettled || p.ChildDue > 0 || !p.May(LifePermissions.Travel)) ||
                p.ChildDue != 0 && (p.ChildDue <= Day || p.ChildDue > Day + _rules.GrowthWait ||
                    p.Partner <= p.Id || !p.May(LifePermissions.FamilyGrowth)) ||
                initial && (!p.Alive || p.Travelling || p.ChildDue != 0))
                throw new ArgumentException("Invalid population record " + p.Id);
        }

        private void ValidateLinks()
        {
            int reserved = 0;
            foreach (int head in _heads)
            {
                var first = _people[head];
                int family = 0;
                for (int i = head; i >= 0; i = _nextKin[i])
                {
                    ref var p = ref _people[i];
                    if (first.District != p.District || first.Destination != p.Destination ||
                        first.DestinationDue != p.DestinationDue)
                        throw new ArgumentException("Split household.");
                    family++;
                    if (p.ChildDue > 0) { reserved++; family++; }
                    bool minor = p.AgeDays / _rules.Year < _rules.Adult;
                    if (minor != (p.Guardian != 0)) throw new ArgumentException("Missing or obsolete guardian.");
                    if (minor)
                    {
                        if (!_index.TryGetValue(p.Guardian, out int index)) throw new ArgumentException("Missing guardian.");
                        var guardian = _people[index];
                        if (!guardian.Alive || guardian.Household != p.Household ||
                            guardian.AgeDays / _rules.Year < _rules.Adult) throw new ArgumentException("Invalid guardian.");
                    }
                    if (p.Partner != 0)
                    {
                        if (minor || !_index.TryGetValue(p.Partner, out int index))
                            throw new ArgumentException("Unknown household partner.");
                        var partner = _people[index];
                        if (!partner.Alive || partner.Household != p.Household || partner.Partner != p.Id ||
                            partner.Id == p.Id || CloseKin(p, partner) ||
                            p.ChildDue != 0 && (partner.StoryProtected || !partner.May(LifePermissions.FamilyGrowth)))
                            throw new ArgumentException("Inconsistent household agreement.");
                    }
                }
                if (family > _rules.FamilyLimit) throw new ArgumentException("Family limit exceeded.");
            }
            for (int i = 0; i < _count; ++i)
            {
                var p = _people[i];
                if (p.LastPeer != 0 && (p.LastPeer == p.Id || !_index.ContainsKey(p.LastPeer)) ||
                    (p.ParentA == 0) != (p.ParentB == 0) || p.ParentA != 0 && (p.ParentA == p.ParentB ||
                        p.ParentA >= p.Id || p.ParentB >= p.Id || !_index.ContainsKey(p.ParentA) ||
                        !_index.ContainsKey(p.ParentB))) throw new ArgumentException("Invalid ancestry or social ID.");
                if (!p.Travelling) continue;
                bool reachable = false;
                foreach (var r in _routes)
                    if (r.From == p.District && r.To == p.Destination && p.DestinationDue <= Day + r.Days)
                        reachable = true;
                if (!reachable) throw new ArgumentException("Missing itinerary.");
            }
            if (_count + reserved > _rules.RosterLimit) throw new ArgumentException("Unfunded family reservations.");
        }

        public PopulationSnapshot Capture()
        {
            var people = new LifeRecord[_count];
            Array.Copy(_people, people, _count);
            var history = new PopulationEvent[(int)Math.Min(_history.Length, _through)];
            for (int i = 0; i < history.Length; ++i)
                if (!TryEvent(_through - history.Length + i + 1, out history[i]))
                    throw new InvalidOperationException("Incomplete population journal.");
            return new PopulationSnapshot
            {
                Format = HasIdentities ? 2 : 1, Day = Day, Session = Session, Seed = _seed, NextId = _next, Through = _through,
                Community = CaptureCommunity(),
                InitialResidents = _initial, Rules = _rules, People = people, Supply = (DistrictSupply[])_supply.Clone(),
                Census = (DistrictCensus[])_census.Clone(), Routes = (TravelCorridor[])_routes.Clone(),
                Recent = history, Social = _relations.Capture(),
                DeliveryRequired = RequiresConfirmation, Delivered = _delivered,
                Undelivered = Pending?.Copy() ?? Array.Empty<PopulationEvent>(),
                UnmetGrowth = UnmetGrowth, DeferredDeaths = DeferredDeaths, FullSocialGraph = FullSocialGraph
            };
        }

        public static PopulationDirector Restore(long session, PopulationSnapshot save)
        {
            if (save == null || (save.Format != 1 && save.Format != 2) ||
                save.Format == 1 && save.Community != null && save.Community.Format != 0 ||
                save.Format == 2 && save.Community == null || session != save.Session || save.Day < 0 || save.Day > MaxDay ||
                save.Through < 0 || save.Through > long.MaxValue / 2 || save.InitialResidents < 0 ||
                save.People == null || save.InitialResidents > save.People.Length || save.Census == null ||
                save.Supply == null || save.Supply.Length != save.Census.Length || save.Recent == null ||
                save.Social == null || save.Social.Last.Number > long.MaxValue / 2 ||
                save.Recent.Length != Math.Min(save.Through, save.Rules.HistoryLimit) ||
                save.UnmetGrowth < 0 || save.DeferredDeaths < 0 || save.FullSocialGraph < 0)
                throw new ArgumentException("Invalid population snapshot header.");
            return new PopulationDirector(session, save.Seed, save.Rules, save.People, save.Supply, save.Routes, save);
        }

        private void ReadHistory(PopulationSnapshot save)
        {
            if (save.NextId < _next || save.NextId > long.MaxValue - 2L * _rules.RosterLimit - 1 ||
                save.Social.Bonds.Length > save.Rules.SocialLimit) throw new ArgumentException("Invalid identity frontier.");
            _next = save.NextId;
            _initial = save.InitialResidents;
            UnmetGrowth = save.UnmetGrowth;
            DeferredDeaths = save.DeferredDeaths;
            FullSocialGraph = save.FullSocialGraph;
            long births = 0, deaths = 0, inwards = 0, outwards = 0;
            var original = new int[_census.Length];
            var born = new int[_census.Length];
            var died = new int[_census.Length];
            for (int i = 0; i < _count; i++)
            {
                var person = _people[i];
                int origin = _districts[person.OriginDistrict];
                if (person.BornOn == 0) original[origin]++;
                else born[origin]++;
                if (!person.Alive) died[_districts[person.District]]++;
            }
            var ids = new HashSet<int>();
            foreach (var row in save.Census)
            {
                if (!ids.Add(row.Id) || !_districts.TryGetValue(row.Id, out int slot))
                    throw new ArgumentException("Duplicate or unknown district.");
                var before = _census[slot];
                if (row.Births != born[slot] || row.Deaths != died[slot] ||
                    row.Residents != original[slot] + row.Births - row.Deaths + row.Arrivals - row.Departures ||
                    row.ConfirmedShifts < 0 || row.MealsDelivered < row.ServedMeals || row.WaterDelivered < row.ServedWater ||
                    row.UnderfedDays < row.Hungry || row.UnhousedDays < row.Unhoused ||
                    row.Residents != before.Residents || row.Children != before.Children || row.Youths != before.Youths ||
                    row.WorkingAge != before.WorkingAge || row.Elders != before.Elders || row.Workers != before.Workers ||
                    row.Jobless != before.Jobless || row.Ill != before.Ill || row.Recovering != before.Recovering ||
                    row.ReservedArrivals != before.ReservedArrivals || row.Departing != before.Departing ||
                    row.ReservedBirths != before.ReservedBirths || row.FreeBeds != before.FreeBeds ||
                    row.Vacancies != before.Vacancies || row.Capacity != before.Capacity || row.Target != before.Target ||
                    !(Math.Abs(row.Strain - before.Strain) < 1e-8) || !(Math.Abs(row.SmoothedGap) <= 10000000) ||
                    !(row.OfferCredit >= 0 && row.OfferCredit <= 2 * _rules.FamilyLimit) ||
                    row.Births < 0 || row.Births > _count || row.Deaths < 0 || row.Deaths > _count ||
                    row.Arrivals < 0 || row.Arrivals > save.Through || row.Departures < 0 || row.Departures > save.Through ||
                    row.ServedMeals < 0 || row.ServedWater < 0 || row.Unhoused < 0 || row.Hungry < 0 ||
                    row.Treated < 0 || row.NewIllnesses < 0 || row.Recoveries < 0 || row.Retired < 0 || row.SeatsPlanned < 0)
                    throw new ArgumentException("Inconsistent district census.");
                _census[slot] = row;
                births = checked(births + row.Births);
                deaths = checked(deaths + row.Deaths);
                inwards = checked(inwards + row.Arrivals);
                outwards = checked(outwards + row.Departures);
            }
            if (inwards != outwards || _initial + births != _count || _count - deaths != Living)
                throw new ArgumentException("The population balance must close.");
            foreach (var edge in save.Social.Bonds)
                if (!_index.ContainsKey(edge.Owner) || !_index.ContainsKey(edge.Other))
                    throw new ArgumentException("Unknown relationship participant.");
            if (save.Social.Last.Number > 0 && (!_index.ContainsKey(save.Social.Last.Owner) ||
                !_index.ContainsKey(save.Social.Last.Other))) throw new ArgumentException("Unknown last exchange.");
            _through = save.Through;
            long last = 0;
            for (int i = 0; i < save.Recent.Length; ++i)
            {
                var row = save.Recent[i];
                if (row.Number != _through - save.Recent.Length + i + 1 || row.Day < last || row.Day > Day ||
                    !_index.ContainsKey(row.Person) || (uint)row.Kind > (uint)PopulationEventType.CaregiverChanged ||
                    row.Other != 0 && !_index.ContainsKey(row.Other) || !_districts.ContainsKey(row.District) ||
                    row.Destination != 0 && !_districts.ContainsKey(row.Destination))
                    throw new ArgumentException("Invalid population journal.");
                last = row.Day;
                _history[(int)((row.Number - 1) % _history.Length)] = row;
            }
            RestoreDelivery(save);
            if (save.Format == 2) LoadCommunity(save.Community);
        }
    }
}
