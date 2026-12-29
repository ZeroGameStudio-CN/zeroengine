using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    public enum RoutineNeed { Meal, Drink, Privacy, Hygiene, Rest, Work, Company, Leisure, Care }

    /// <summary>A feasible round trip from the same base. Includes travel and cleanup.
    /// The provider owns availability, path, permission, skill and resource checks.</summary>
    public readonly struct ActivityOffer
    {
        public readonly int Id, Duration, Price, Preference;
        public readonly long Available, End;
        public readonly RoutineNeed Need;
        public readonly bool Allowed;

        public ActivityOffer(int id, RoutineNeed need, int duration, long available = 0,
            long end = long.MaxValue, int price = 0, int preference = 0, bool allowed = true)
        {
            if (id < 0 || need < RoutineNeed.Meal || need > RoutineNeed.Care ||
                duration < 1 || price < 0 || available < 0 || end <= available)
                throw new ArgumentException("Invalid activity quote.");
            Id = id;
            Need = need;
            Duration = duration;
            Available = available;
            End = end;
            Price = price;
            Preference = preference;
            Allowed = allowed;
        }

        internal bool TrySchedule(long now, long due, int budget, out ActivityStep step)
        {
            long start = Math.Max(Available, now);
            if (!Allowed || Price > budget || start > Math.Min(End, due) - Duration)
            {
                step = default;
                return false;
            }
            step = new ActivityStep(this, start);
            return true;
        }
    }

    public readonly struct ActivityStep
    {
        public readonly ActivityOffer Offer;
        public readonly long Start;
        public long Finish => Start + Offer.Duration;
        internal ActivityStep(ActivityOffer offer, long start) { Offer = offer; Start = start; }
    }

    public readonly struct ActivityPair
    {
        public readonly ActivityStep First, Second;
        internal ActivityPair(ActivityStep first, ActivityStep second) { First = first; Second = second; }

        internal bool BetterThan(in ActivityPair other, RoutineNeed urgent)
        {
            if (other.First.Offer.Duration == 0) return true;
            long critical = First.Offer.Need == urgent ? First.Finish : Second.Finish;
            long previous = other.First.Offer.Need == urgent ? other.First.Finish : other.Second.Finish;
            if (critical != previous) return critical < previous;
            long absent = (long)First.Offer.Duration + Second.Offer.Duration;
            long oldAbsent = (long)other.First.Offer.Duration + other.Second.Offer.Duration;
            if (absent != oldAbsent) return absent < oldAbsent;
            if (Second.Finish != other.Second.Finish) return Second.Finish < other.Second.Finish;
            long preference = (long)First.Offer.Preference + Second.Offer.Preference;
            long old = (long)other.First.Offer.Preference + other.Second.Offer.Preference;
            if (preference != old) return preference > old;
            int price = First.Offer.Price + Second.Offer.Price;
            int oldPrice = other.First.Offer.Price + other.Second.Offer.Price;
            if (price != oldPrice) return price < oldPrice;
            return First.Offer.Id == other.First.Offer.Id
                ? Second.Offer.Id < other.Second.Offer.Id : First.Offer.Id < other.First.Offer.Id;
        }
    }

    public enum PlanResult { Found, NoFeasiblePair, TooManyOffers }

    public static class ActivityPlanner
    {
        /// <summary>Two competing obligations with hard deadlines. No implicit reservation.
        /// Evaluate one bounded shortlist. If it overflows the caller must narrow it or retry.</summary>
        public static PlanResult ChoosePair(IReadOnlyList<ActivityOffer> offers, long now, int money,
            RoutineNeed a, long dueA, RoutineNeed b, long dueB, out ActivityPair plan, int maxOffers = 32)
        {
            if (offers == null) throw new ArgumentNullException(nameof(offers));
            if (a == b || now < 0 || money < 0 || dueA < 0 || dueB < 0 || maxOffers < 2 ||
                a < RoutineNeed.Meal || a > RoutineNeed.Care || b < RoutineNeed.Meal || b > RoutineNeed.Care)
                throw new ArgumentException("Invalid obligations.");
            plan = default;
            if (offers.Count > maxOffers) return PlanResult.TooManyOffers;
            var urgent = dueA <= dueB ? a : b;
            for (int i = 0; i < offers.Count; i++)
            {
                var first = offers[i];
                if (first.Duration == 0) throw new ArgumentException("Uninitialized activity offer.");
                for (int j = 0; j < i; ++j)
                    if (offers[j].Id == first.Id) throw new ArgumentException("Duplicate activity id.");
                if (first.Need != a && first.Need != b) continue;
                if (!first.TrySchedule(now, first.Need == a ? dueA : dueB, money, out var firstStep)) continue;
                var next = first.Need == a ? b : a;
                for (int j = 0; j < offers.Count; j++)
                {
                    var second = offers[j];
                    if (second.Need != next || !second.TrySchedule(firstStep.Finish,
                        next == a ? dueA : dueB, money - first.Price, out var secondStep)) continue;
                    var candidate = new ActivityPair(firstStep, secondStep);
                    if (candidate.BetterThan(plan, urgent)) plan = candidate;
                }
            }
            return plan.First.Offer.Duration > 0 ? PlanResult.Found : PlanResult.NoFeasiblePair;
        }
    }
}
