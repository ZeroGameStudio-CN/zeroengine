using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class MutualAidTests
    {
        private static PopulationDirector Begin(int n = 7)
        {
            var people = new LifeRecord[n];
            for (int i = 0; i < n; i++)
                people[i] = new LifeRecord
                {
                    Id = i + 1, District = 1, Household = 10, Permissions = LifePermissions.Ordinary,
                    Empathy = 60, Sociability = 70, AgeDays = 29 * 360
                };
            var rules = PopulationRules.Default;
            rules.FamilyLimit = 16;
            rules.IllnessPerYear = rules.BackgroundMortality = rules.ElderMortalityAt65 = 0;
            rules.AnnualMeetings = 0;
            return new PopulationDirector(161, 4, rules, people,
                new[] { new DistrictSupply { Id = 1, Beds = n, Jobs = n, Meals = 2*n, Water = 4*n, Safety = 100 } },
                Array.Empty<TravelCorridor>());
        }

        private static AidMember CanGive(long x) => new AidMember(x, true, true, 0);
        private static AidMember Hungry(long x, int need = 1, int urgency = 0, int wait = 0) =>
            new AidMember(x, true, false, need, urgency, wait);
        private static AidAccess Link(int a, int b, int minutes = 1) => new AidAccess(a, b, minutes);

        [Test]
        public void OwnNeedsOutstandingCommitmentsAndTomorrowComeFirst()
        {
            Assert.Zero(AidMember.Surplus(14, 0, 6, 6, 3, 1));
            Assert.AreEqual(1, AidMember.Surplus(15, 0, 6, 6, 3, 1));
            Assert.Zero(AidMember.Surplus(18, 4, 6, 6, 3, 1));
            Assert.AreEqual(2, AidMember.Surplus(1000, 4, 6, 6, 3, 2));
            Assert.Zero(AidMember.Surplus(100, int.MaxValue, int.MaxValue, int.MaxValue, 1, 4));
            Assert.Throws<ArgumentOutOfRangeException>(() => AidMember.Surplus(10, 0, 0, 0, 0, 2));
        }

        [Test]
        public void APartialMealDoesNotDisplaceAFullyFundedOne()
        {
            var w = Begin();
            var row = new[] { CanGive(1), CanGive(2), Hungry(4, 2, 99), Hungry(5), Hungry(6) };
            var routes = new[] { Link(1,4), Link(2,4), Link(1,5), Link(2,6) };
            var plan = w.PlanAid(row, routes, 0);
            Assert.AreEqual(3, plan.Requests);
            Assert.AreEqual(2, plan.Covered);
            Assert.AreEqual(2, plan.Units);
            Assert.AreEqual(5, plan.At(0).To);
            Assert.AreEqual(6, plan.At(1).To);
            Assert.Zero(w.LastEvent);
            Assert.Zero(w.LastExchange);
            Assert.Zero(w.Census(1).MealsDelivered);
            Assert.Zero(w.PlanAid(row, new[] { Link(1,4) }, 0).Units);
        }

        [Test]
        public void AVolunteerCanTakeTheLongerTripWhenTheCloserHouseHasAnAlternative()
        {
            var w = Begin();
            var roster = new[] { CanGive(1), CanGive(2), CanGive(3), Hungry(4, 2), Hungry(5) };
            var paths = new[] { Link(1,4,1), Link(1,5,9), Link(2,4,3), Link(3,4,4) };
            var a = w.PlanAid(roster, paths, 0);
            Array.Reverse(paths);
            Array.Reverse(roster);
            var b = PopulationDirector.Restore(161, w.Capture()).PlanAid(roster, paths, 0);
            Assert.AreEqual(2, a.Covered);
            Assert.AreEqual(3, a.Units);
            Assert.AreEqual(5, a.At(0).To);
            for (int i = 0; i < a.Units; ++i) Assert.AreEqual(a.At(i), b.At(i));
        }

        [Test]
        public void WaitingAndActualAccessMatterAndEqualPrioritiesRotate()
        {
            var w = Begin();
            var r = new[] { CanGive(1), Hungry(2), Hungry(3) };
            var path = new[] { Link(1,2,1), Link(1,3,1) };
            Assert.AreEqual(2, w.PlanAid(r, path, 0).At(0).To);
            w.AdvanceTo(1,1);
            Assert.AreEqual(3, w.PlanAid(r, path, 0).At(0).To);
            path[1] = Link(1,3,30);
            Assert.AreEqual(2, w.PlanAid(r, path, 0).At(0).To);
            r[2] = Hungry(3,1,0,40);
            Assert.AreEqual(3, w.PlanAid(r, path, 0).At(0).To);
            r[2] = new AidMember(3, false, false, 1);
            Assert.AreEqual(2, w.PlanAid(r, path, 0).At(0).To);
            Assert.Zero(w.PlanAid(r, path, 100).Covered);
            Assert.True(w.Hold(1, true));
            Assert.Zero(w.PlanAid(r, path, 0).Covered);
        }

        [Test]
        public void AHistoryOfFrightCanLeadToRefusalWithoutChangingTheLedger()
        {
            var w = Begin();
            var r = new[] { CanGive(1), Hungry(2) };
            var paths = new[] { Link(1,2) };
            Assert.AreEqual(1, w.PlanAid(r, paths, 0).Units);
            Assert.AreEqual(SocialResult.Recorded, w.Observe(new SocialExchange(1,0,1,2,SocialAct.Fright,95)));
            Assert.Zero(w.PlanAid(r, paths, 0).Units);
            Assert.AreEqual(1, w.LastExchange);
            Assert.Zero(w.LastEvent);
        }

        [Test]
        public void FailClosedOnDuplicatePathsUnknownPeopleOrOverBudgetGroup()
        {
            var w = Begin();
            var r = new[] { CanGive(1), Hungry(2) };
            var paths = new[] { Link(1,2), Link(1,2) };
            Assert.Throws<ArgumentException>(() => w.PlanAid(r, paths, 0));
            Assert.Throws<ArgumentException>(() => w.PlanAid(new[] { CanGive(3), Hungry(3) }, paths, 0));
            Assert.Throws<ArgumentException>(() => w.PlanAid(new AidMember[13], paths, 0));
            Assert.Throws<ArgumentException>(() => w.PlanAid(r, new[] { Link(1,7) }, 0));
            Assert.Throws<ArgumentException>(() => w.PlanAid(new[] { CanGive(99) }, Array.Empty<AidAccess>(), 1));
            Assert.Throws<ArgumentException>(() => new AidMember(2,true,true,1));
            Assert.Throws<ArgumentException>(() => Link(1,2,-1));
        }

        // Independent brute force enumerates assignments of four donors to three households.
        private static int Oracle(int mask, int i, int a, int b, int c)
        {
            if (i == 4) return (a == 2 ? 1 : 0) + b + c;
            int best = Oracle(mask, i+1, a,b,c);
            if (a < 2 && (mask & 1 << (3*i)) != 0) best = Math.Max(best, Oracle(mask,i+1,a+1,b,c));
            if (b == 0 && (mask & 2 << (3*i)) != 0) best = Math.Max(best, Oracle(mask,i+1,a,1,c));
            if (c == 0 && (mask & 4 << (3*i)) != 0) best = Math.Max(best, Oracle(mask,i+1,a,b,1));
            return best;
        }

        [Test]
        public void All4096ReachabilityGraphsAgreeWithExhaustiveCoverage()
        {
            var w = Begin();
            var roster = new[] { CanGive(1), CanGive(2), CanGive(3), CanGive(4), Hungry(5,2), Hungry(6), Hungry(7) };
            var paths = new List<AidAccess>();
            for (int mask = 0; mask < 4096; mask++)
            {
                paths.Clear();
                for (int i = 0; i < 4; ++i)
                    for (int j = 0; j < 3; ++j)
                        if ((mask & 1 << (i*3+j)) != 0) paths.Add(Link(i+1,j+5));
                var plan = w.PlanAid(roster, paths, 0);
                int donors = 0, x = 0, y = 0, z = 0;
                for (int i = 0; i < plan.Units; ++i)
                {
                    var unit = plan.At(i);
                    int bit = 1 << (int)unit.From;
                    if ((donors & bit) != 0 || !paths.Contains(unit)) Assert.Fail("Invalid assignment " + mask);
                    donors |= bit;
                    if (unit.To == 5) x++;
                    if (unit.To == 6) y++;
                    if (unit.To == 7) z++;
                }
                if ((x != 0 && x != 2) || y > 1 || z > 1 || x / 2 + y + z != plan.Covered ||
                    plan.Covered != Oracle(mask,0,0,0,0)) Assert.Fail("Coverage mismatch " + mask);
            }
        }
    }
}
