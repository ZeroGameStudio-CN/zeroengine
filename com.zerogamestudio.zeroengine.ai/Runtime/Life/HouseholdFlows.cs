using System;

namespace ZeroEngine.AI.Life
{
    public sealed partial class PopulationDirector
    {
        private static bool CanMeet(in LifeRecord a, in LifeRecord b) => a.Alive && b.Alive && !a.Travelling &&
            !b.Travelling && a.Id != b.Id && a.District == b.District;

        private static bool ImmediateKin(in LifeRecord a, in LifeRecord b) =>
            a.ParentA == b.Id || a.ParentB == b.Id || b.ParentA == a.Id || b.ParentB == a.Id ||
            a.ParentA > 0 && (a.ParentA == b.ParentA || a.ParentA == b.ParentB) ||
            a.ParentB > 0 && (a.ParentB == b.ParentA || a.ParentB == b.ParentB);

        // Compare both generations without scanning a district. Parent IDs are retained after death.
        // Existing extended families can live together, but automatic pair formation excludes close kin.
        private bool CloseKin(in LifeRecord a, in LifeRecord b)
        {
            if (ImmediateKin(a, b) || RelatedByEvidence(a,b)) return true;
            bool left = a.ParentA > 0;
            bool right = b.ParentA > 0;
            if (!left && !right) return false;
            if (left && (!_index.ContainsKey(a.ParentA) || !_index.ContainsKey(a.ParentB)) ||
                right && (!_index.ContainsKey(b.ParentA) || !_index.ContainsKey(b.ParentB)))
                throw new ArgumentException("Unknown family member.");
            if (left && (ImmediateKin(Find(a.ParentA), b) || ImmediateKin(Find(a.ParentB), b))) return true;
            if (right && (ImmediateKin(Find(b.ParentA), a) || ImmediateKin(Find(b.ParentB), a))) return true;
            if (!left || !right) return false;
            return ImmediateKin(Find(a.ParentA), Find(b.ParentA)) || ImmediateKin(Find(a.ParentA), Find(b.ParentB)) ||
                ImmediateKin(Find(a.ParentB), Find(b.ParentA)) || ImmediateKin(Find(a.ParentB), Find(b.ParentB));
        }

        private void Exchange(int a, int b, SocialAct kind, int strength)
        {
            var fact = new SocialExchange(_relations.LastNumber + 1, Day, _people[a].Id, _people[b].Id, kind, strength);
            var result = Observe(fact);
            if (result == SocialResult.AtCapacity) FullSocialGraph++;
        }

        private void MeetNeighbours()
        {
            if (_rules.AnnualMeetings == 0) return;
            for (int d = 0; d < _present.Length; ++d)
            {
                var local = _present[d];
                // In strict mode, the host supplies the real encounters. Co-location in a city is not evidence.
                if (local.Count < 2 || _supply[d].ReceiptsRequired) continue;
                for (int k = 0; k < local.Count; k++)
                {
                    int i = local[k];
                    ref var p = ref _people[i];
                    if (!p.May(LifePermissions.Social) || p.Unsettled || p.StoryProtected ||
                        Draw(p.Id, 11) >= (.35 + .0065 * p.Sociability) * _rules.AnnualMeetings / _rules.Year)
                        continue;
                    int j;
                    if (p.Partner != 0 && Draw(p.Id, 12) < .36) j = _index[p.Partner];
                    else if (p.LastPeer != 0 && Draw(p.Id, 34) < .22 &&
                        _index.TryGetValue(p.LastPeer, out int last) && CanMeet(p, _people[last])) j = last;
                    else if (Draw(p.Id, 35) < .09)
                    {
                        int skip = 1 + (int)(Draw(p.Id, 36) * (local.Count - 1));
                        j = local[(k + skip) % local.Count];
                    }
                    else
                    {
                        int width = Math.Min(4, local.Count - 1);
                        int offset = 1 + (int)(Draw(p.Id, 13) * width);
                        j = local[(k + (Draw(p.Id, 14) < .5 ? offset : local.Count - offset)) % local.Count];
                    }
                    ref var other = ref _people[j];
                    if (!other.May(LifePermissions.Social) || other.StoryProtected || other.Unsettled ||
                        !CanMeet(p, other)) continue;
                    var bond = Relation(p.Id, other.Id);
                    if (bond.Avoids && Draw(p.Id, 15) > .10) continue;
                    // A social evaluation changes opinion only. It cannot create a meal, a promise or a debt.
                    SocialAct act = p.HasJob && other.HasJob && Draw(p.Id, 16) < .68
                        ? SocialAct.Cooperation : SocialAct.Conversation;
                    if (p.Health == Wellbeing.Ill && _service[i].ReceivedCare &&
                        Draw(p.Id, 31) < HelpWillingness(other.Id, p.Id))
                        act = SocialAct.Help;
                    else if (bond.Grievance > .12 && Draw(p.Id, 32) < .55 * other.Empathy / 100)
                        act = SocialAct.Reconcile;
                    else if (Draw(p.Id, 33) < .012 + .26 * Math.Max(p.Strain, other.Strain))
                        act = SocialAct.Disagreement;
                    Exchange(i, j, act, 25 + p.Sociability / 2);
                    if (act != SocialAct.Help && act != SocialAct.Reconcile)
                        Exchange(j, i, act, 22 + other.Sociability / 2);
                }
            }
        }

        public double HelpWillingness(long actor, long recipient)
        {
            var a = Find(actor);
            var b = Find(recipient);
            if (!CanMeet(a, b) || a.Unsettled || a.Health != Wellbeing.Well ||
                !a.May(LifePermissions.Social) || a.AgeDays / _rules.Year < _rules.Adult) return 0;
            var link = Relation(actor, recipient);
            return LifeMath.Acceptance(-1.9 + .026 * a.Empathy + 2.2 * link.Affinity -
                1.4 * a.Strain + (a.Household == b.Household ? 1.15 : 0) - link.Fear);
        }

        private bool AvailableToPartner(int index)
        {
            ref var p = ref _people[index];
            if (!p.Alive || p.StoryProtected || p.Unsettled || p.Travelling || p.Partner != 0 || p.ChildDue > 0 ||
                p.Health != Wellbeing.Well || p.Stage(_rules) != LifeStage.WorkingAge ||
                !p.May(LifePermissions.IndependentHome | LifePermissions.Social) ||
                Day - p.LastChange < _rules.NewHouseholdDelay) return false;
            for (int i = _families[p.Household]; i >= 0; i = _nextKin[i])
                if (_people[i].Guardian == p.Id) return false;
            return true;
        }

        // This is a shared household, not a narrative marriage. Neither occupant moves districts,
        // spends the other's money or relinquishes previous responsibilities.
        private void FormHouseholds()
        {
            if (_rules.FormationPerYear == 0) return;
            foreach (var local in _present)
            {
                if (local.Count < 2) continue;
                int start = (int)(Day / _rules.LinkReviewDays % local.Count);
                for (int n = 0; n < local.Count; ++n)
                {
                    int cursor = (start + n) % local.Count;
                    int a = local[cursor];
                    ref var p = ref _people[a];
                    if (!AvailableToPartner(a) ||
                        Draw(p.Id, 17) >= LifeMath.Chance(_rules.FormationPerYear, _rules.LinkReviewDays, _rules.Year))
                        continue;
                    double best = .05;
                    int found = -1;
                    // A known person may be distant in the roster. Include the last real contact,
                    // then review a small local group. Membership and permissions are checked again.
                    for (int k = 0; k <= Math.Min(12, local.Count - 1); k++)
                    {
                        int b;
                        if (k > 0) b = local[(cursor + k) % local.Count];
                        else if (p.LastPeer == 0 || !_index.TryGetValue(p.LastPeer, out b)) continue;
                        ref var q = ref _people[b];
                        if (p.District != q.District || p.Household == q.Household ||
                            !AvailableToPartner(b) || CloseKin(p, q)) continue;
                        var one = Relation(p.Id, q.Id);
                        var two = Relation(q.Id, p.Id);
                        double mutual = Math.Min(one.Affinity, two.Affinity);
                        if (one.Avoids || two.Avoids || mutual <= best) continue;
                        found = b;
                        best = mutual;
                    }
                    if (found < 0) continue;
                    ref var partner = ref _people[found];
                    // Use a new household key not tied to a spatial slot. No duplicate IDs after load.
                    long household = _next++;
                    p.Household = partner.Household = household;
                    p.Partner = partner.Id;
                    partner.Partner = p.Id;
                    p.LastChange = partner.LastChange = Day;
                    Add(PopulationEventType.HouseholdFormed, p, partner.Id);
                }
            }
        }

        private void CompleteMoves()
        {
            // Only one committed crossing changes the count. A later closure stops new departures,
            // not families that already hold a reserved onward journey.
            for (int i = 0; i < _count; ++i)
            {
                ref var p = ref _people[i];
                if (!p.Travelling || Day < p.DestinationDue) continue;
                _census[_districts[p.District]].Departures++;
                _census[_districts[p.Destination]].Arrivals++;
                Add(PopulationEventType.Moved, p, 0, p.Destination);
                p.District = p.Destination;
                p.Destination = 0;
                p.DestinationDue = 0;
                p.LastChange = p.LastMove = Day;
                p.Unemployment = 0;
                p.HasJob = false;
            }
        }

        private double Quality(int d)
        {
            var c = _census[d];
            var z = _supply[d];
            double space = Math.Max(-1, Math.Min(1, (double)(c.Capacity - c.Residents) / Math.Max(1, c.Capacity)));
            double work = (double)z.Jobs / Math.Max(c.WorkingAge, 1);
            double advertisedJobs = (double)c.Vacancies / Math.Max(1, z.Jobs);
            double roomForOffers = Math.Max(0, Math.Min(1, c.SmoothedGap / Math.Max(1, .25 * c.Capacity)));
            // A recruitment notice adds no money. Its attraction is bounded by both actual vacancies
            // and sustained household room. When no job is on offer the term vanishes.
            return .25 * z.Safety / 100 + .22 * z.PayIndex / 100 + .23 * Math.Min(work, 1) +
                .30 * space - .50 * c.Strain + .48 * advertisedJobs * roomForOffers;
        }

        private bool WillMove(int head, in TravelCorridor road, int seats, double destinationBenefit,
            out int size, out int workers)
        {
            size = workers = 0;
            double strain = 0, unemployment = 0, roots = 0;
            bool adult = false;
            for (int i = head; i >= 0; i = _nextKin[i])
            {
                ref var p = ref _people[i];
                if (!p.May(LifePermissions.Travel) || p.StoryProtected || p.Unsettled || p.Travelling ||
                    p.Health != Wellbeing.Well || p.ChildDue > 0 || Day - p.LastChange < _rules.MinimumResidence ||
                    p.LastMove != 0 && Day - p.LastMove < _rules.MoveCooldown || ++size > seats) return false;
                if (EligibleWorker(p)) workers++;
                if (p.AgeDays / _rules.Year >= _rules.Adult) adult = true;
                strain += p.Strain;
                unemployment += p.Unemployment;
                roots += p.Resolve * .01;
                if (p.LastPeer == 0 || !_index.TryGetValue(p.LastPeer, out int at)) continue;
                ref var peer = ref _people[at];
                if (!peer.Alive || peer.Household == p.Household) continue;
                double affinity = Relation(p.Id, peer.Id).Affinity;
                if (peer.District == road.From) roots += affinity;
                if (peer.District == road.To) roots -= affinity;
            }
            if (!adult || workers == 0) return false;
            double push = 1.75 * strain / size + 1.2 * unemployment / size;
            double gain = 4.2 * destinationBenefit + push - .78 * roots / size - .015 * road.Hardship;
            if (gain <= 0) return false;
            double rate = _rules.LeavingPerYear * LifeMath.Acceptance(gain - 1) * Math.Min(3, gain + .30);
            return Draw(_people[head].Id, unchecked(23u + (uint)road.To)) <
                LifeMath.Chance(rate, _rules.LinkReviewDays, _rules.Year);
        }

        private void OfferRoutes()
        {
            if (_routes.Length == 0 || _heads.Count == 0) return;
            int epoch = (int)(Day / _rules.LinkReviewDays);
            for (int pass = 0; pass < _routes.Length; ++pass)
            {
                var link = _routes[(epoch + pass) % _routes.Length];
                if (!link.Open || link.SeatsPerReview == 0) continue;
                int from = _districts[link.From], to = _districts[link.To];
                ref var src = ref _census[from];
                ref var dst = ref _census[to];
                if (_supply[to].IntakeClosed) continue;
                int seats = Math.Min(link.SeatsPerReview, (int)dst.OfferCredit);
                seats = Math.Min(seats, Math.Min(dst.FreeBeds, dst.Target - dst.Residents -
                    dst.ReservedBirths - dst.ReservedArrivals));
                if (seats <= 0 || dst.Vacancies == 0) continue;
                double delta = Quality(to) - Quality(from);
                int offset = (int)(LifeMath.Sample(_seed, link.From, Day, 19) % (ulong)_heads.Count);
                for (int k = 0; k < _heads.Count && seats > 0 && dst.Vacancies > 0; ++k)
                {
                    int head = _heads[(offset + k) % _heads.Count];
                    if (_people[head].District != link.From ||
                        !WillMove(head, link, seats, delta, out int n, out int jobs) || jobs > dst.Vacancies) continue;
                    for (int i = head; i >= 0; i = _nextKin[i])
                    {
                        ref var p = ref _people[i];
                        p.Destination = link.To;
                        p.DestinationDue = Day + link.Days;
                        if (p.HasJob) { p.HasJob = false; --src.Workers; }
                        else if (EligibleWorker(p)) --src.Jobless;
                        Add(PopulationEventType.PlannedMove, p, 0, link.To);
                    }
                    dst.ReservedArrivals += n;
                    dst.SeatsPlanned += n;
                    src.Departing += n;
                    _pendingWorkers[to] += jobs;
                    dst.OfferCredit -= n;
                    seats -= n;
                    RefreshCapacity(from);
                    RefreshCapacity(to);
                }
            }
            // Omit confirmed departures from any additional meetings in the same day.
            Recount();
        }
    }
}
