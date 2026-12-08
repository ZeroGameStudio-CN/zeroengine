using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ZeroEngine.BehaviorTree
{
    /// <summary>
    /// Compose a compatibility selection after checking every rule in its authored order.
    /// The caller supplies the existing integer random source and each legacy observation.
    /// </summary>
    public sealed class LegacyWeightedSelection<TRule>
    {
        private List<int> _eligible;
        private List<int> _bestPriority;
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
                int lastEligible = -1;
                // Avoid Mono's generic array type test on the non-array path.
                if (rules is Array && rules is TRule[] array)
                {
                    for (int i = 0; i < array.Length; i++)
                        if (isEligible(array[i])) lastEligible = RecordEligible(lastEligible, i);
                }
                else
                {
                    for (int i = 0; i < rules.Count; i++)
                        if (isEligible(rules[i])) lastEligible = RecordEligible(lastEligible, i);
                }

                if (lastEligible < 0) return false;
                if (_eligible != null && _eligible.Count > 0)
                {
                    _eligible.Add(lastEligible);
                    while (_eligible.Count > 1)
                    {
                        int selected = ChooseFromBestPriority(rules, priority, effectiveWeight, draw);
                        if (!isSuppressed(rules[selected]))
                        {
                            selectedOrdinal = selected;
                            return true;
                        }
                        _eligible.Remove(selected);
                    }
                    lastEligible = _eligible[0];
                }

                if (isSuppressed(rules[lastEligible])) return false;
                selectedOrdinal = lastEligible;
                return true;
            }
            finally
            {
                _eligible?.Clear();
                _selecting = false;
            }
        }

        // Keep a lone match in the caller's local. Earlier ordinals enter the buffer in authored order.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int RecordEligible(int previous, int ordinal)
        {
            if (previous >= 0)
            {
                _eligible ??= new List<int>();
                _eligible.Add(previous);
            }
            return ordinal;
        }

        private int ChooseFromBestPriority(IReadOnlyList<TRule> rules, Func<TRule, int> priority,
            Func<TRule, int> weight, Func<int, int, int> draw)
        {
            int smallest = int.MaxValue;
            for (int i = 0; i < _eligible.Count; i++)
                smallest = Math.Min(smallest, priority(rules[_eligible[i]]));
            var bestPriority = _bestPriority ??= new List<int>();
            bestPriority.Clear();
            for (int i = 0; i < _eligible.Count; i++)
            {
                int ordinal = _eligible[i];
                if (priority(rules[ordinal]) == smallest) bestPriority.Add(ordinal);
            }

            int total = 0;
            for (int i = 0; i < bestPriority.Count; i++)
                total = checked(total + weight(rules[bestPriority[i]]));
            if (total == 0) return bestPriority[draw(0, bestPriority.Count)];

            int selection = draw(0, total);
            int partial = 0;
            for (int i = 0; i < bestPriority.Count; i++)
            {
                int ordinal = bestPriority[i];
                partial = unchecked(partial + weight(rules[ordinal]));
                if (selection < partial) return ordinal;
            }
            return bestPriority[bestPriority.Count - 1];
        }
    }
}
