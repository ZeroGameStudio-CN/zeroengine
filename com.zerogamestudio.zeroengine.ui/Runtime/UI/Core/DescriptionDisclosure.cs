using System;

namespace ZeroEngine.UI
{
    /// <summary>Shared by the descriptions on one page. An item without details leaves the preference intact.</summary>
    public sealed class DescriptionDisclosure
    {
        public bool Expanded { get; private set; }
        public event Action<bool> Changed;

        public DescriptionDisclosure(bool initiallyExpanded = false)
        {
            Expanded = initiallyExpanded;
        }

        public void SetExpanded(bool expanded)
        {
            if (Expanded == expanded) return;
            Expanded = expanded;
            Changed?.Invoke(expanded);
        }
    }
}
