using System;

namespace ZeroEngine.GameFeel
{
    /// <summary>Independent, first-contact anchored groups for bounded global signal upgrades.</summary>
    public sealed class FeedbackContactGroups
    {
        private sealed class Group
        {
            internal readonly FeedbackBatchCounter Contacts;
            internal FeedbackKey Beat;
            internal double Start;
            internal Group(int capacity) => Contacts = new FeedbackBatchCounter(capacity);
        }

        private readonly Group[] groups;
        private readonly double window;
        private double latest = double.NegativeInfinity;

        public FeedbackContactGroups(double windowSeconds, int groupCapacity, int contactCapacity)
        {
            if (!(windowSeconds > 0) || double.IsInfinity(windowSeconds))
                throw new ArgumentOutOfRangeException(nameof(windowSeconds));
            if (groupCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(groupCapacity));
            groups = new Group[groupCapacity];
            for (int i = 0; i < groups.Length; ++i) groups[i] = new Group(contactCapacity);
            window = windowSeconds;
        }

        public int Observe(FeedbackKey beat, FeedbackKey contact, double now)
        {
            if (!beat.IsValid || !contact.IsValid || !(now >= 0) || double.IsInfinity(now)) return 1;
            if (now < latest) Reset();
            latest = now;
            Group free = null;
            foreach (var group in groups)
            {
                if (!group.Beat.IsValid || now >= group.Start + window)
                {
                    free ??= group;
                    continue;
                }
                if (group.Beat != beat) continue;
                group.Contacts.Observe(contact, 1, now, group.Start + window);
                return group.Contacts.Count;
            }

            if (free == null) return 1;
            free.Start = now;
            free.Beat = beat;
            free.Contacts.Reset();
            free.Contacts.Observe(contact, 1, now, now + window);
            return 1;
        }

        public void Reset()
        {
            foreach (var group in groups) group.Beat = default;
            latest = double.NegativeInfinity;
        }

        public static float Scale(int contacts, int maximumExtra, float increment)
        {
            if (contacts <= 1 || maximumExtra <= 0 || !(increment > 0) || float.IsInfinity(increment)) return 1;
            return 1 + Math.Min(contacts - 1, maximumExtra) * increment;
        }
    }
}
