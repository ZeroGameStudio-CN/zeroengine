using System;
using System.Collections.Generic;

namespace ZeroEngine.BehaviorTree
{
    /// <summary>
    /// Compose a compatibility selection after checking every rule in its authored order.
    /// The caller supplies the existing integer random source and each legacy observation.
    /// </summary>
    public sealed class LegacyWeightedSelection<TRule>
    {
        private readonly List<int> _eligible = new();
        private readonly List<int> _bestPriority = new();
        private bool _selecting;

        public bool TrySelect(IReadOnlyList<TRule> rules, Func<TRule, bool> isEligible, Func<TRule, int> priority,
            Func<TRule, int> effectiveWeight, Func<int, int, int> draw, Func<TRule, bool> isSuppressed, out int selectedOrdinal)
        {
            if (rules == null) throw new ArgumentNullException(nameof(rules));
            if (isEligible == null) throw new ArgumentNullException(nameof(isEligible));
            if (priority == null) throw new ArgumentNullException(nameof(priority));
            if (effectiveWeight == null) throw new ArgumentNullException(nameof(effectiveWeight));
            if (draw == null) throw new ArgumentNullException(nameof(draw));
            if (isSuppressed == null) throw new ArgumentNullException(nameof(isSuppressed));
            if (_selecting) throw new InvalidOperationException("Selection must run on the owning actor's simulation step.");
            selectedOrdinal = -1;
            _selecting = true;
            try
            {
                for (int i = 0; i < rules.Count; i++)
                    if (isEligible(rules[i])) _eligible.Add(i);

                while (_eligible.Count != 0)
                {
                    int selected = _eligible.Count == 1 ? _eligible[0] : ChooseFromBestPriority(rules, priority, effectiveWeight, draw);
                    if (!isSuppressed(rules[selected]))
                    {
                        selectedOrdinal = selected;
                        return true;
                    }
                    _eligible.Remove(selected);
                }
                return false;
            }
            finally
            {
                _eligible.Clear();
                _bestPriority.Clear();
                _selecting = false;
            }
        }

        private int ChooseFromBestPriority(IReadOnlyList<TRule> rules, Func<TRule, int> priority,
            Func<TRule, int> weight, Func<int, int, int> draw)
        {
            int smallest = int.MaxValue;
            foreach (int ordinal in _eligible) smallest = Math.Min(smallest, priority(rules[ordinal]));
            _bestPriority.Clear();
            foreach (int ordinal in _eligible)
                if (priority(rules[ordinal]) == smallest) _bestPriority.Add(ordinal);

            int total = 0;
            foreach (int ordinal in _bestPriority) total = checked(total + weight(rules[ordinal]));
            if (total == 0) return _bestPriority[draw(0, _bestPriority.Count)];

            int selection = draw(0, total);
            int partial = 0;
            foreach (int ordinal in _bestPriority)
            {
                partial = unchecked(partial + weight(rules[ordinal]));
                if (selection < partial) return ordinal;
            }
            return _bestPriority[_bestPriority.Count - 1];
        }
    }
}
