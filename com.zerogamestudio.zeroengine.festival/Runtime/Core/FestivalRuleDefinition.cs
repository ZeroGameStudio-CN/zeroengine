using System;
using System.Collections.Generic;

namespace ZeroEngine.Festival
{
    /// <summary>
    /// Pure C# specification of a festival and its date rules.
    /// </summary>
    public sealed class FestivalRuleDefinition
    {
        public string Id { get; }
        public string DisplayName { get; }
        public int Priority { get; }
        public bool ExclusivePrimary { get; }
        public bool RequireVerifiedClock { get; }
        public IReadOnlyList<IFestivalDateRule> Rules { get; }

        public FestivalRuleDefinition(
            string id,
            string displayName,
            int priority,
            bool exclusivePrimary,
            IReadOnlyList<IFestivalDateRule> rules,
            bool requireVerifiedClock = false)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("Festival ID cannot be empty.", nameof(id));

            Id = id.Trim();
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Id : displayName.Trim();
            Priority = priority;
            ExclusivePrimary = exclusivePrimary;
            RequireVerifiedClock = requireVerifiedClock;
            Rules = rules ?? Array.Empty<IFestivalDateRule>();
        }

        public bool TryMatch(DateTime date, out FestivalOccurrence matchedOccurrence)
        {
            matchedOccurrence = default;
            DateTime d = date.Date;
            if (Rules.Count == 0)
                return false;

            var buffer = new List<FestivalOccurrence>(4);
            for (int r = 0; r < Rules.Count; r++)
            {
                IFestivalDateRule rule = Rules[r];
                if (rule == null)
                    continue;

                buffer.Clear();
                // Inspect previous, current, and next anchor year to handle year-wrapping and lunar boundaries.
                rule.CollectOccurrencesForYear(d.Year - 1, buffer);
                rule.CollectOccurrencesForYear(d.Year, buffer);
                rule.CollectOccurrencesForYear(d.Year + 1, buffer);

                for (int i = 0; i < buffer.Count; i++)
                {
                    if (buffer[i].Contains(d))
                    {
                        matchedOccurrence = buffer[i];
                        return true;
                    }
                }
            }

            return false;
        }

        public void CollectYearOccurrences(int gregorianYear, List<FestivalOccurrence> results)
        {
            if (results == null || Rules.Count == 0)
                return;

            DateTime yearStart = new DateTime(gregorianYear, 1, 1);
            DateTime yearEnd = new DateTime(gregorianYear, 12, 31);
            var buffer = new List<FestivalOccurrence>(4);
            var seen = new HashSet<(DateTime, DateTime)>();

            for (int r = 0; r < Rules.Count; r++)
            {
                IFestivalDateRule rule = Rules[r];
                if (rule == null)
                    continue;

                buffer.Clear();
                rule.CollectOccurrencesForYear(gregorianYear - 1, buffer);
                rule.CollectOccurrencesForYear(gregorianYear, buffer);
                rule.CollectOccurrencesForYear(gregorianYear + 1, buffer);

                for (int i = 0; i < buffer.Count; i++)
                {
                    var occ = buffer[i];
                    if (occ.EndDate < yearStart || occ.StartDate > yearEnd)
                        continue;

                    if (seen.Add((occ.StartDate, occ.EndDate)))
                        results.Add(occ);
                }
            }
        }
    }
}
