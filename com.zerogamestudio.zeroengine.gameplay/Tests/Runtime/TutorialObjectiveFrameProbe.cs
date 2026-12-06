using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.Tutorial.Tests.Runtime
{
    internal sealed class TutorialObjectiveFrameProbe
    {
        private readonly GameObject card;
        private readonly TMP_Text counter;
        private readonly string completedCount;
        private readonly List<string> visibleCounts = new();
        private readonly List<double> visibleTimes = new();

        public IReadOnlyList<string> VisibleCounts => visibleCounts;
        public IReadOnlyList<double> VisibleTimes => visibleTimes;
        public double? HiddenAt { get; private set; }

        public TutorialObjectiveFrameProbe(GameObject card, TMP_Text counter, string completedCount)
        {
            this.card = card;
            this.counter = counter;
            this.completedCount = completedCount;
        }

        public void Observe(double elapsed)
        {
            string previous = visibleCounts.Count > 0 ? visibleCounts[^1] : null;
            if (!card || !card.activeInHierarchy)
            {
                if (previous == completedCount)
                    HiddenAt ??= elapsed;
                return;
            }

            if (!counter || !counter.isActiveAndEnabled) return;
            string visible = counter.text;
            if (string.IsNullOrEmpty(visible) || visible == previous) return;
            visibleCounts.Add(visible);
            visibleTimes.Add(elapsed);
        }
    }
}
