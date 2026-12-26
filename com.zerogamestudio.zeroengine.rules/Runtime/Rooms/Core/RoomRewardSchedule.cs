using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ZeroEngine.Rooms
{
    // Retains the existing weighted ticket bag and per-step distinct reward rule.
    // Room eligibility and explicit reward overrides remain with the reward owner.
    public sealed class RoomRewardSchedule
    {
        private readonly uint seed;
        private readonly GenerationProfileId profile;
        private readonly KeyValuePair<string, int>[] tickets;
        private readonly Dictionary<int, string[]> bags = new Dictionary<int, string[]>();
        public RoomRewardSchedule(uint seed, GenerationProfileId profile, IReadOnlyDictionary<string, int> ticketCounts)
        {
            if (!profile.IsValid) throw new ArgumentException("A reward schedule needs its generation profile.");
            tickets = (ticketCounts ?? throw new ArgumentNullException(nameof(ticketCounts))).OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            if (tickets.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 1))
                throw new ArgumentException("Reward tickets must be positive and have explicit keys.");
            this.seed = seed; this.profile = profile;
        }

        public string Resolve(int cycleIndex, int globalStep, int doorOrdinal, ISet<string> usedAtStep, string noRewardKey)
        {
            if (cycleIndex < 0 || globalStep < 1 || doorOrdinal < 0) throw new ArgumentOutOfRangeException(nameof(globalStep));
            if (noRewardKey == null) throw new ArgumentNullException(nameof(noRewardKey));
            if (!bags.TryGetValue(cycleIndex, out var bag))
            {
                int total = 0;
                foreach (var pair in tickets) total = checked(total + pair.Value);
                bag = new string[total];
                int position = 0;
                foreach (var pair in tickets)
                    for (int i = 0; i < pair.Value; i++) bag[position++] = pair.Key;
                var random = RoomPlanRandom.For(seed, "room-reward-bag", profile.Value + "/" + cycleIndex.ToString(CultureInfo.InvariantCulture));
                for (int i = bag.Length - 1; i > 0; i--)
                {
                    int other = (int)random.Below((ulong)(i + 1));
                    (bag[i], bag[other]) = (bag[other], bag[i]);
                }
                bags.Add(cycleIndex, bag);
            }
            if (bag.Length == 0) return noRewardKey;
            int start = (int)(((long)(globalStep - 1) * 2L + doorOrdinal) % bag.Length);
            for (int offset = 0; offset < bag.Length; offset++)
            {
                string selected = bag[(start + offset) % bag.Length];
                if (usedAtStep != null && usedAtStep.Contains(selected)) continue;
                usedAtStep?.Add(selected);
                return selected;
            }
            return noRewardKey;
        }
    }
}
