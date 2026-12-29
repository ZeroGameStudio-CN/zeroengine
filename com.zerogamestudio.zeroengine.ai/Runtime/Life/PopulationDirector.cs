using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>
    /// Single-owner, calendar-driven simulation. Supply changes, confirmed contacts and control holds
    /// arrive only at whole-day boundaries. Each advance has an explicit day budget. Scene visibility is not an input.
    /// </summary>
    public sealed partial class PopulationDirector
    {
        private readonly PopulationRules _rules;
        private readonly long _seed;
        private readonly Dictionary<long, int> _index = new Dictionary<long, int>();
        private readonly Dictionary<int, int> _districts = new Dictionary<int, int>();
        private readonly DistrictSupply[] _supply;
        private readonly DistrictCensus[] _census;
        private readonly TravelCorridor[] _routes;
        private readonly PopulationEvent[] _history;
        private readonly int[] _portions, _drinks, _shelter, _treatment, _working, _pendingWorkers;
        private readonly List<int>[] _present;
        private LifeRecord[] _people;
        private LivingReceipt[] _service;
        private int[] _nextKin;
        private readonly Dictionary<long, int> _families = new Dictionary<long, int>();
        private readonly List<int> _heads = new List<int>();
        private SocialHistory _relations;
        private long _through, _initial, _next;
        private int _count;
        private bool _needsReceipts;
        public long Session { get; }
        public long Day { get; private set; }
        public int Count => _count;
        public int DistrictCount => _supply.Length;
        public int Living { get; private set; }
        public int Bonds => _relations.Count;
        public long LastEvent => _through;
        public long LastExchange => _relations.LastNumber;
        public long NextIdentity => _next;
        public PopulationRules Rules => _rules;
        public long UnmetGrowth { get; private set; }
        public long DeferredDeaths { get; private set; }
        public long FullSocialGraph { get; private set; }

        public PopulationDirector(long session, long seed, in PopulationRules rules, IReadOnlyList<LifeRecord> residents,
            IReadOnlyList<DistrictSupply> supply, IReadOnlyList<TravelCorridor> corridors)
            : this(session, seed, rules, residents, supply, corridors, null) { }

        private PopulationDirector(long session, long seed, in PopulationRules rules, IReadOnlyList<LifeRecord> residents,
            IReadOnlyList<DistrictSupply> supply, IReadOnlyList<TravelCorridor> corridors, PopulationSnapshot saved)
        {
            rules.Validate();
            if (session < 1 || supply == null || supply.Count < 1 || supply.Count > 256 || residents == null ||
                residents.Count > rules.RosterLimit || corridors == null || corridors.Count > 4096)
                throw new ArgumentException("Invalid world inputs.");
            Session = session;
            _rules = rules;
            _seed = seed;
            Day = saved?.Day ?? 0;
            _count = residents.Count;
            _people = new LifeRecord[Math.Min(rules.RosterLimit, Math.Max(16, _count))];
            _nextKin = new int[_people.Length];
            _service = new LivingReceipt[_people.Length];
            _history = new PopulationEvent[rules.HistoryLimit];
            _relations = saved == null ? new SocialHistory(rules.SocialLimit) : SocialHistory.Restore(saved.Social);
            if (_relations.Capacity != rules.SocialLimit || _relations.Time != Day)
                throw new ArgumentException("Inconsistent personal memory.");
            int n = supply.Count;
            _supply = new DistrictSupply[n];
            _census = new DistrictCensus[n];
            _portions = new int[n];
            _drinks = new int[n];
            _shelter = new int[n];
            _treatment = new int[n];
            _working = new int[n];
            _pendingWorkers = new int[n];
            _present = new List<int>[n];
            for (int i = 0; i < n; i++) _supply[i] = supply[i];
            Array.Sort(_supply, (a, b) => a.Id.CompareTo(b.Id));
            for (int i = 0; i < n; ++i)
            {
                _supply[i].Validate();
                _districts.Add(_supply[i].Id, i);
                _census[i].Id = _supply[i].Id;
                _present[i] = new List<int>();
                _needsReceipts |= _supply[i].ReceiptsRequired;
            }
            _routes = new TravelCorridor[corridors.Count];
            for (int i = 0; i < _routes.Length; ++i)
            {
                var r = corridors[i];
                if (!_districts.ContainsKey(r.From) || !_districts.ContainsKey(r.To) || r.From == r.To ||
                    r.Days < 1 || r.SeatsPerReview < 0 || (uint)r.Hardship > 100)
                    throw new ArgumentException("Invalid migration corridor.");
                _routes[i] = r;
            }
            Array.Sort(_routes, (a,b) => a.From != b.From ? a.From.CompareTo(b.From) : a.To.CompareTo(b.To));
            for (int i = 1; i < _routes.Length; ++i)
                if (_routes[i - 1].From == _routes[i].From && _routes[i - 1].To == _routes[i].To)
                    throw new ArgumentException("A corridor is registered twice.");
            for (int i = 0; i < _count; i++) _people[i] = residents[i];
            Array.Sort(_people, 0, _count, Comparer<LifeRecord>.Create((a, b) => a.Id.CompareTo(b.Id)));
            long highest = 0;
            for (int i = 0; i < _count; ++i)
            {
                if (saved == null && _people[i].OriginDistrict == 0) _people[i].OriginDistrict = _people[i].District;
                var p = _people[i];
                ValidateIdentity(p, saved == null);
                _index.Add(p.Id, i);
                highest = Math.Max(highest, Math.Max(p.Id, p.Household));
                if (p.Alive) Living++;
            }
            if (highest > long.MaxValue - 1000000000000000L) throw new ArgumentException("No ID space.");
            _next = highest + 1;
            _initial = _count;
            RebuildFamilies();
            ValidateLinks();
            Recount();
            if (saved != null) ReadHistory(saved);
        }

        public LifeRecord At(int index) => (uint)index < _count ? _people[index] : throw new ArgumentOutOfRangeException(nameof(index));
        public LifeRecord Find(long id) => _people[_index[id]];
        public DistrictCensus Census(int district) => _census[_districts[district]];
        public DistrictSupply Supply(int district) => _supply[_districts[district]];
        public SocialBond Relation(long owner, long other) => _relations.Read(owner, other);
        public bool TryEvent(long number, out PopulationEvent fact)
        {
            fact = default;
            if (number <= 0 || number <= _through - _history.Length || number > _through) return false;
            fact = _history[(int)((number - 1) % _history.Length)];
            return true;
        }

        public void SetCapacity(in DistrictSupply next)
        {
            next.Validate();
            int i = _districts[next.Id];
            if (next.ReceiptsRequired != _supply[i].ReceiptsRequired)
                throw new ArgumentException("Changing cash and supply ownership requires a new session.");
            _supply[i] = next;
            RefreshCapacity(i);
            if (next.IntakeClosed || _census[i].Target <= _census[i].Residents +
                _census[i].ReservedBirths + _census[i].ReservedArrivals) _census[i].OfferCredit = 0;
        }

        public bool SetRoute(int origin, int destination, bool open)
        {
            for (int i = 0; i < _routes.Length; ++i)
                if (_routes[i].From == origin && _routes[i].To == destination)
                {
                    _routes[i].Open = open;
                    return true;
                }
            return false;
        }

        /// <summary>Escrow, story control, open tasks and untransferred rights hold a resident in place.</summary>
        public bool Hold(long id, bool held)
        {
            if (!_index.TryGetValue(id, out int i) || !_people[i].Alive || _people[i].Travelling) return false;
            _people[i].Unsettled = held;
            return true;
        }

        public SocialResult Observe(in SocialExchange fact)
        {
            if (!_index.TryGetValue(fact.Owner, out int a) || !_index.TryGetValue(fact.Other, out int b))
                return SocialResult.Invalid;
            if (fact.Number > _relations.LastNumber && (!CanMeet(_people[a], _people[b]) ||
                !_people[a].May(LifePermissions.Social))) return SocialResult.Invalid;
            var result = _relations.Record(fact);
            if (result == SocialResult.Recorded && fact.Source == EvidenceSource.Experienced)
            {
                _people[a].LastPeer = fact.Other;
                PersonalChange(a,fact.Act,fact.Strength);
            }
            return result;
        }

        /// <summary>Returns true only at the requested date. Never discards elapsed game days.</summary>
        public bool AdvanceTo(long target, int dayBudget)
        {
            if (_needsReceipts) throw new InvalidOperationException("Supply receipts are required.");
            if (target < Day || target > MaxDay || dayBudget < 1) throw new ArgumentOutOfRangeException(nameof(target));
            if (Day < target && Pending != null) throw new InvalidOperationException("Confirm the previous day first.");
            while (Day < target && dayBudget-- > 0 && Pending == null) NextDay();
            return Day == target;
        }

        /// <summary>Receipts are aligned by identity, not array order. Reject incomplete, duplicate or excessive
        /// allocations before changing time, people, reserves or the event history.</summary>
        public void AdvanceSettledDay(long nextDay, IReadOnlyList<LivingReceipt> inputs)
        {
            if (Pending != null) throw new InvalidOperationException("Confirm the previous day first.");
            if (!_needsReceipts || inputs == null || nextDay != Day + 1 || nextDay > MaxDay)
                throw new ArgumentException("Invalid settlement boundary.");
            Array.Clear(_service, 0, _count);
            ResetBudgets();
            for (int j = 0; j < inputs.Count; j++)
            {
                var r = inputs[j];
                if (!_index.TryGetValue(r.Person, out int i) || _service[i].Person != 0)
                    throw new ArgumentException("Unknown or repeated receipt.");
                ref var p = ref _people[i];
                int slot = _districts[p.District];
                if (!p.Alive || !_supply[slot].ReceiptsRequired || (uint)r.Meals > _rules.MealsPerDay ||
                    (uint)r.Water > _rules.WaterPerDay || r.Worked && !CanWork(p) ||
                    r.ReceivedCare && p.Health != Wellbeing.Ill || (_portions[slot] -= r.Meals) < 0 ||
                    (_drinks[slot] -= r.Water) < 0 || r.Worked && --_working[slot] < 0 ||
                    r.HasShelter && --_shelter[slot] < 0 || r.ReceivedCare && --_treatment[slot] < 0)
                    throw new ArgumentException("Receipt exceeds available resources or rights.");
                _service[i] = r;
            }
            for (int i = 0; i < _count; i++)
                if (_people[i].Alive && _supply[_districts[_people[i].District]].ReceiptsRequired && _service[i].Person == 0)
                    throw new ArgumentException("Missing living receipt.");
            NextDay();
        }

        private const long MaxDay = 100000000L;

        private void Add(PopulationEventType kind, in LifeRecord person, long other = 0, int destination = 0)
        {
            long sequence = ++_through;
            _history[(int)((sequence - 1) % _history.Length)] = new PopulationEvent
            {
                Number = sequence, Kind = kind, Day = Day, Person = person.Id, Other = other,
                District = person.District, Destination = destination
            };
            _collecting?.Add(_history[(int)((sequence - 1) % _history.Length)]);
            OnIdentityEvent(kind,person,destination);
        }

        private void NextDay()
        {
            Day++;
            _relations.AdvanceTo(Day);
            Distribute();
            UpdateLives();
            CompleteMoves();
            RebuildFamilies();
            DeliverChildren();
            Recount();
            UpdateSignals();
            MeetNeighbours();
            if (Day % _rules.LinkReviewDays == 0)
            {
                FormHouseholds();
                RebuildFamilies();
                if (HasIdentities)
                    for (int i=0; i<_count; i++) FindTrade(i);
                PlanGrowth();
                OfferRoutes();
            }
            if (Day % _rules.Year == 0) _relations.Prune(_rules.Year, .075);
            PublishDay();
        }

        private double Draw(long id, uint stream) => LifeMath.Unit(_seed, id, Day, stream);

        private void RebuildFamilies()
        {
            _families.Clear();
            _heads.Clear();
            for (int i = _count - 1; i >= 0; i--)
            {
                var p = _people[i];
                if (!p.Alive) continue;
                _nextKin[i] = _families.TryGetValue(p.Household, out int prior) ? prior : -1;
                _families[p.Household] = i;
            }
            for (int i = 0; i < _count; i++)
                if (_people[i].Alive && _families[_people[i].Household] == i) _heads.Add(i);
        }

        private void Recount()
        {
            Array.Clear(_pendingWorkers, 0, _pendingWorkers.Length);
            for (int d = 0; d < _census.Length; ++d)
            {
                ref var c = ref _census[d];
                c.Residents = c.Children = c.Youths = c.WorkingAge = c.Elders = 0;
                c.Workers = c.Jobless = c.Ill = c.Recovering = c.ReservedArrivals = c.Departing = c.ReservedBirths = 0;
                c.Strain = 0;
                _present[d].Clear();
            }
            for (int i = 0; i < _count; i++)
            {
                ref var p = ref _people[i];
                if (!p.Alive) continue;
                int d = _districts[p.District];
                ref var c = ref _census[d];
                c.Residents++;
                c.Strain += p.Strain;
                switch (p.Stage(_rules))
                {
                    case LifeStage.Child: c.Children++; break;
                    case LifeStage.Youth: c.Youths++; break;
                    case LifeStage.WorkingAge: c.WorkingAge++; break;
                    case LifeStage.Elder: c.Elders++; break;
                }
                if (p.Health == Wellbeing.Ill) c.Ill++;
                if (p.Health == Wellbeing.Convalescing) c.Recovering++;
                if (p.HasJob) c.Workers++;
                else if (CanWork(p)) c.Jobless++;
                if (p.ChildDue != 0) c.ReservedBirths++;
                if (p.Travelling)
                {
                    c.Departing++;
                    int target = _districts[p.Destination];
                    _census[target].ReservedArrivals++;
                    if (EligibleWorker(p)) _pendingWorkers[target]++;
                }
                else _present[d].Add(i);
            }
            for (int i = 0; i < _census.Length; i++)
            {
                if (_census[i].Residents > 0) _census[i].Strain /= _census[i].Residents;
                RefreshCapacity(i);
            }
        }

        private void RefreshCapacity(int i)
        {
            ref var c = ref _census[i];
            var z = _supply[i];
            c.Capacity = Math.Min(Math.Min(z.Beds, z.Meals / _rules.MealsPerDay),
                Math.Min(z.Water / _rules.WaterPerDay, (int)Math.Floor(z.Jobs / _rules.WorkingShare)));
            c.Target = (int)Math.Floor(c.Capacity * _rules.TargetOccupancy);
            c.FreeBeds = Math.Max(0, z.Beds - c.Residents - c.ReservedArrivals - c.ReservedBirths);
            c.Vacancies = Math.Max(0, z.Jobs - c.Workers - _pendingWorkers[i]);
        }

        private void UpdateSignals()
        {
            double alpha = 1 - Math.Exp(-1 / _rules.SmoothingDays);
            for (int i = 0; i < _census.Length; ++i)
            {
                ref var c = ref _census[i];
                int projection = c.Residents + c.ReservedArrivals + c.ReservedBirths - c.Departing;
                double gap = c.Target - projection;
                c.SmoothedGap += alpha * (gap - c.SmoothedGap);
                double permitted = Math.Min(gap, c.SmoothedGap) - _rules.Margin * c.Capacity;
                if (permitted <= 0 || c.FreeBeds == 0 || c.Vacancies == 0 || _supply[i].IntakeClosed)
                    c.OfferCredit = 0;
                else c.OfferCredit = Math.Min(Math.Min(c.FreeBeds, 2 * _rules.FamilyLimit),
                    c.OfferCredit + permitted / _rules.ResponseDays);
            }
        }
    }
}
