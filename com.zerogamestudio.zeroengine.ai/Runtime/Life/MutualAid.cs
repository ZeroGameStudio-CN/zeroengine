using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    /// <summary>One participant at one handoff opportunity. A volunteer may carry one spare unit.
    /// The host owns the actual inventory, cost, consent, access and receipts.</summary>
    public readonly struct AidMember
    {
        public readonly long Person;
        public readonly bool WillParticipate, CanSpareOne;
        public readonly int Missing, Urgency, WaitingDays;
        public AidMember(long person, bool willing, bool canSpareOne, int missing, int urgency = 0, int waitingDays = 0)
        {
            if (person <= 0 || (uint)missing > 64 || (uint)urgency > 100 || waitingDays < 0 || canSpareOne && missing > 0)
                throw new ArgumentException("Invalid assistance budget.");
            Person = person;
            WillParticipate = willing;
            CanSpareOne = canSpareOne;
            Missing = missing;
            Urgency = urgency;
            WaitingDays = waitingDays;
        }

        /// <summary>Only unencumbered cash after meeting one's own needs can fund a gift.
        /// Do not count wages that have not actually arrived or credit that could be requested.</summary>
        public static int Surplus(int cash, int committed, int ownCost, int reserve, int price, int slots)
        {
            if (cash < 0 || committed < 0 || ownCost < 0 || reserve < 0 || price <= 0 || slots < 0)
                throw new ArgumentOutOfRangeException();
            long disposable = (long)cash - committed - ownCost - reserve;
            return (int)Math.Min(slots, Math.Max(0, disposable / price));
        }
    }

    /// <summary>Directed access already confirmed by the host for this review. Absent edges cannot be used.</summary>
    public readonly struct AidAccess
    {
        public readonly long From, To;
        public readonly int Minutes;
        public AidAccess(long from, long to, int minutes)
        {
            if (from < 1 || to < 1 || from == to || (uint)minutes > 1000000)
                throw new ArgumentException("Invalid assistance link.");
            From = from;
            To = to;
            Minutes = minutes;
        }
    }

    public sealed class AidPlan
    {
        private readonly AidAccess[] _offers;
        public long Session { get; }
        public long Day { get; }
        public int Requests { get; }
        public int Covered { get; }
        public int Units => _offers.Length;
        public AidAccess At(int index) => _offers[index];

        internal AidPlan(long session, long day, int requests, int covered, AidAccess[] offers)
        {
            Session = session;
            Day = day;
            Requests = requests;
            Covered = covered;
            _offers = offers;
        }
    }

    public sealed partial class PopulationDirector
    {
        // One physical meeting at a time. The bound covers occupants of an ordinary household plus visitors.
        // Never silently discard participants or run an exponential algorithm over the whole world.
        public const int MaxAidGroup = 12;

        private struct Match
        {
            public bool Possible;
            public int Covered, Priority, Cost;
            public ulong Choice;
            public bool Better(in Match other) =>
                !other.Possible || (Covered != other.Covered ? Covered > other.Covered :
                    Priority != other.Priority ? Priority > other.Priority : Cost < other.Cost);
        }

        /// <summary>Exact small-group matching. Prefer complete rations, then vulnerability and waiting time,
        /// then short willing trips. No stock, cash, time, memory or authority changes in this method.</summary>
        public AidPlan PlanAid(IReadOnlyList<AidMember> members, IReadOnlyList<AidAccess> access, int minimumWillingness)
        {
            if (members == null || access == null || members.Count > MaxAidGroup ||
                access.Count > members.Count * members.Count || (uint)minimumWillingness > 100)
                throw new ArgumentException("Invalid assistance review.");
            var group = new AidMember[members.Count];
            for (int i = 0; i < members.Count; i++) group[i] = members[i];
            Array.Sort(group, (a, b) => a.Person.CompareTo(b.Person));
            var slots = new Dictionary<long, int>(group.Length);
            var givers = new int[group.Length];
            var needs = new int[group.Length];
            int offers = 0, requests = 0;
            for (int i = 0; i < group.Length; i++)
            {
                var m = group[i];
                if (!_index.TryGetValue(m.Person, out int index) || !slots.TryAdd(m.Person, i))
                    throw new ArgumentException("Unknown or repeated participant.");
                ref var resident = ref _people[index];
                if (!m.WillParticipate || !resident.Alive || resident.Travelling || resident.Unsettled ||
                    !resident.May(LifePermissions.Social)) continue;
                if (m.CanSpareOne && resident.Health == Wellbeing.Well &&
                    resident.AgeDays / _rules.Year >= _rules.Adult) givers[offers++] = i;
                if (m.Missing > 0) needs[requests++] = i;
            }

            var paths = new AidAccess[group.Length, group.Length];
            for (int i = 0; i < access.Count; i++)
            {
                var path = access[i];
                if (!slots.TryGetValue(path.From, out int a) || !slots.TryGetValue(path.To, out int b) ||
                    paths[a,b].From != 0 || !group[a].CanSpareOne || group[b].Missing < 1)
                    throw new ArgumentException("Unmatched or repeated path.");
                paths[a,b] = path;
            }
            if (requests == 0 || offers == 0 || access.Count == 0)
                return new AidPlan(Session, Day, requests, 0, Array.Empty<AidAccess>());

            int size = 1 << offers;
            var count = new int[size];
            for (int i = 1; i < size; i++) count[i] = count[i >> 1] + (i & 1);
            var dp = new Match[size];
            dp[0].Possible = true;
            var best = dp[0];
            var cost = new int[offers];
            // A rotating first review avoids permanently favouring one identifier at exact ties.
            int start = (int)(Day % requests);
            for (int turn = 0; turn < requests; turn++)
            {
                int to = needs[(turn + start) % requests];
                var target = group[to];
                int allowed = 0;
                for (int g = 0; g < offers; g++)
                {
                    var edge = paths[givers[g],to];
                    if (edge.From == 0 || Relation(edge.From, edge.To).Avoids) continue;
                    double willingness = HelpWillingness(edge.From, edge.To);
                    if (willingness <= 0 || willingness * 100 < minimumWillingness) continue;
                    allowed |= 1 << g;
                    cost[g] = edge.Minutes + (int)Math.Round(30 * (1 - willingness));
                }
                if (count[allowed] < target.Missing) continue;
                var patient = Find(target.Person);
                int priority = target.Urgency + Math.Min(180, target.WaitingDays) +
                    (patient.Health == Wellbeing.Ill ? 35 : 0) + (int)Math.Round(50 * patient.Strain);
                // Every new occupied set is a strict superset. Descending order uses each request once.
                for (int taken = size - 1; taken >= 0; taken--)
                {
                    if (!dp[taken].Possible) continue;
                    int free = allowed & ~taken;
                    if (count[free] < target.Missing) continue;
                    for (int bundle = free; bundle > 0; bundle = (bundle - 1) & free)
                    {
                        if (count[bundle] != target.Missing) continue;
                        var value = dp[taken];
                        value.Covered++;
                        value.Priority += priority;
                        for (int g = 0; g < offers; g++)
                        {
                            if ((bundle & (1 << g)) == 0) continue;
                            value.Cost += cost[g];
                            value.Choice |= (ulong)(to + 1) << (g * 4);
                        }
                        if (!value.Better(dp[taken | bundle])) continue;
                        dp[taken | bundle] = value;
                        if (value.Better(best)) best = value;
                    }
                }
            }
            var selected = new List<AidAccess>(offers);
            for (int g = 0; g < offers; g++)
            {
                int receiver = (int)(best.Choice >> (g * 4) & 15) - 1;
                if (receiver >= 0) selected.Add(paths[givers[g],receiver]);
            }
            return new AidPlan(Session, Day, requests, best.Covered, selected.ToArray());
        }
    }
}
