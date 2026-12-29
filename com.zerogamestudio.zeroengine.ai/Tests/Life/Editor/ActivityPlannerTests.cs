using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class ActivityPlannerTests
    {
        [TestCase(false, false, false)]
        [TestCase(false, false, true)]
        [TestCase(false, true, false)]
        [TestCase(false, true, true)]
        [TestCase(true, false, false)]
        [TestCase(true, false, true)]
        [TestCase(true, true, false)]
        [TestCase(true, true, true)]
        public void CompetingDailyTasksRespectDelayAndUrgency(bool tea, bool occupied, bool food)
        {
            var offers = new[]
            {
                new ActivityOffer(3, RoutineNeed.Privacy, 20),
                new ActivityOffer(2, RoutineNeed.Privacy, 10, occupied ? 30 : 0),
                new ActivityOffer(1, RoutineNeed.Meal, food ? 15 : 25)
            };
            for (int i = 0; i < 2; ++i)
            {
                var status = ActivityPlanner.ChoosePair(offers, 0, 0, RoutineNeed.Privacy, tea ? 25 : 55,
                    RoutineNeed.Meal, 45, out var plan);
                Assert.AreEqual(PlanResult.Found, status);
                Assert.AreEqual(tea ? RoutineNeed.Privacy : RoutineNeed.Meal, plan.First.Offer.Need);
                var trip = tea ? plan.First : plan.Second;
                Assert.AreEqual(tea && occupied ? 3 : 2, trip.Offer.Id);
                Assert.GreaterOrEqual(trip.Start, trip.Offer.Id == 2 && occupied ? 30 : 0);
                Assert.GreaterOrEqual(plan.Second.Start, plan.First.Finish);
                Assert.LessOrEqual((tea ? plan.Second : plan.First).Finish, 45);
                Assert.LessOrEqual(trip.Finish, tea ? 25 : 55);
                Array.Reverse(offers);
            }
        }

        [Test]
        public void InsufficientFundsOrConsentDoesNotConjureLunch()
        {
            var options = new []
            {
                new ActivityOffer(1, RoutineNeed.Meal, 10, price: 3),
                new ActivityOffer(2, RoutineNeed.Privacy, 5, price: 1),
                new ActivityOffer(3, RoutineNeed.Privacy, 4, allowed: false)
            };
            Assert.AreEqual(PlanResult.NoFeasiblePair, ActivityPlanner.ChoosePair(options, 0, 3,
                RoutineNeed.Privacy, 10, RoutineNeed.Meal, 30, out _));
            Assert.AreEqual(PlanResult.TooManyOffers, ActivityPlanner.ChoosePair(options, 0, 4,
                RoutineNeed.Privacy, 10, RoutineNeed.Meal, 30, out _, 2));
            Assert.AreEqual(PlanResult.NoFeasiblePair, ActivityPlanner.ChoosePair(options, long.MaxValue - 2, 4,
                RoutineNeed.Privacy, long.MaxValue, RoutineNeed.Meal, long.MaxValue, out _));
        }

        [Test]
        public void DelayedPressureAndHalfMealSurviveClockJumps()
        {
            var rates = new NeedRates { Hunger = 3, Thirst = 4, Fatigue = -2 };
            var body = new ResidentNeeds(new ResidentNeedState { Hunger = 600, Thirst = 500, Fatigue = 600 });
            body.Consume(100, 200, 7, 10);
            body.Advance(9, rates);
            Assert.AreEqual(0, body.Capture().Privacy);
            var reloaded = new ResidentNeeds(body.Capture());
            for (int i = 10; i <= 250; ++i) body.Advance(i, rates);
            reloaded.Advance(250, rates);
            Assert.AreEqual(body.Capture(), reloaded.Capture());
            Assert.AreEqual(7, reloaded.Capture().Privacy);
            Assert.AreEqual(100, reloaded.Capture().Fatigue);
            reloaded.Complete(RoutineNeed.Privacy, 5);
            Assert.AreEqual(2, reloaded.Capture().Privacy);
            Assert.Throws<ArgumentOutOfRangeException>(() => reloaded.Advance(249, rates));
            Assert.Throws<ArgumentException>(() => new ResidentNeeds(new ResidentNeedState { Pending = 3 }));
        }
    }
}
