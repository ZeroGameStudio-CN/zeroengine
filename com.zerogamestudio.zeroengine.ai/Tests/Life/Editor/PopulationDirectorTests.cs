using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class PopulationDirectorTests
    {
        private const long Session = 81;
        private static PopulationRules Calm()
        {
            var r = PopulationRules.Default;
            r.Year = 60;
            r.LinkReviewDays = 15;
            r.MinimumResidence = 0;
            r.NewHouseholdDelay = 0;
            r.MoveCooldown = 180;
            r.GrowthWait = 8;
            r.GrowthCooldown = 120;
            r.BackgroundMortality = r.ElderMortalityAt65 = r.IllnessPerYear = 0;
            r.AnnualMeetings = 0;
            r.FormationPerYear = r.GrowthPerYear = r.LeavingPerYear = 0;
            r.SmoothingDays = r.ResponseDays = r.TargetOccupancy = 1;
            r.Margin = 0;
            return r;
        }

        private static LifeRecord Person(long id, int years = 29, long family = 1, int zone = 1) => new LifeRecord
        {
            Id = id, Household = family, District = zone, AgeDays = years * 60L,
            Empathy = 60, Sociability = 94, Skill = 50, Resolve = 10, Permissions = LifePermissions.Ordinary
        };

        private static DistrictSupply Zone(int id, int capacity = 16, bool receipts = false) =>
            new DistrictSupply { Id = id, Beds = capacity, Jobs = capacity, Meals = 2 * capacity, Water = 4 * capacity,
                CareSlots = 1, PayIndex = 80, Safety = 90, ReceiptsRequired = receipts };

        private static PopulationDirector World(PopulationRules r, params LifeRecord[] people) =>
            new PopulationDirector(Session, 471, r, people, new[] { Zone(1) }, Array.Empty<TravelCorridor>());

        private static LifeRecord[] Parents()
        {
            var people = new[] { Person(5), Person(6, 30) };
            people[0].Partner = 6;
            people[1].Partner = 5;
            return people;
        }

        private static void Same(PopulationDirector a, PopulationDirector b)
        {
            var x = a.Capture();
            var y = b.Capture();
            Assert.AreEqual(x.Day, y.Day);
            Assert.AreEqual(x.Through, y.Through);
            Assert.AreEqual(x.NextId, y.NextId);
            Assert.AreEqual(x.Social.Last, y.Social.Last);
            CollectionAssert.AreEqual(x.People, y.People);
            CollectionAssert.AreEqual(x.Recent, y.Recent);
            CollectionAssert.AreEqual(x.Census, y.Census);
            CollectionAssert.AreEqual(x.Social.Bonds, y.Social.Bonds);
        }

        [Test]
        public void StorageKeepsEveryLastBitAcrossAReorderedRoundTrip()
        {
            var rules = Calm();
            rules.GrowthPerYear = .010499998364820441;
            var w = World(rules, Person(70), Person(71));
            w.AdvanceTo(710, 710);
            w.Observe(new SocialExchange(1, 710, 70, 71, SocialAct.Disagreement, 57));
            w.Observe(new SocialExchange(2, 710, 71, 70, SocialAct.Help, 73));
            w.AdvanceTo(719, 9);
            Assert.AreEqual(2, w.Bonds);
            var before = w.Capture();
            var archive = PopulationArchive.Capture(w);
            Assert.Zero(archive.Body.People[0].Strain);
            Assert.Zero(archive.Body.Social.Bonds[1].Trust);
            Assert.Zero(archive.Body.Rules.GrowthPerYear);
            Array.Reverse(archive.Body.People);
            Array.Reverse(archive.Body.Social.Bonds);
            var a = archive.Restore(Session);
            var b = archive.Restore(Session);
            Same(w, a);
            Same(a, b);
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(rules.GrowthPerYear),
                BitConverter.DoubleToInt64Bits(b.Rules.GrowthPerYear));
            Assert.AreEqual(BitConverter.DoubleToInt64Bits(before.People[1].Strain),
                BitConverter.DoubleToInt64Bits(b.At(1).Strain));
            Assert.Zero(archive.Body.People[1].Strain);
            a.AdvanceTo(3600, 3600);
            w.AdvanceTo(3600, 3600);
            Same(w, a);
        }

        [TestCase("session")]
        [TestCase("missing")]
        [TestCase("duplicate")]
        [TestCase("nonfinite")]
        [TestCase("identity")]
        [TestCase("order")]
        public void RejectsWrongOrAmbiguousStoredValues(string issue)
        {
            var w = World(Calm(), Person(1), Person(2));
            w.AdvanceTo(21, 21);
            var save = PopulationArchive.Capture(w);
            if (issue == "session") save.Body.Session++;
            if (issue == "missing") Array.Resize(ref save.Numbers, save.Numbers.Length-1);
            if (issue == "duplicate") save.Body.People[0].Strain = .1;
            if (issue == "nonfinite") save.Numbers[5] = BitConverter.DoubleToInt64Bits(double.NaN);
            if (issue == "identity") save.Numbers[18]++;
            if (issue == "order") save.Numbers[1]++;
            Assert.Throws<ArgumentException>(() => save.Restore(Session));
            Assert.AreEqual(21, w.Day);
            Assert.AreEqual(2, w.Living);
        }

        [Test]
        public void SurvivalCompositionIsConsistentAcrossDayLengths()
        {
            Assert.AreEqual(0, LifeMath.Chance(0, 1, 360));
            Assert.AreEqual(1, LifeMath.Chance(1e6, 30, 360));
            Assert.Greater(LifeMath.Chance(1e-16, 1, 360), 0);
            double month = LifeMath.Chance(.8, 30, 360);
            Assert.AreEqual(1 - Math.Pow(1 - month, 12), LifeMath.Chance(.8, 360, 360), 1e-11);
            Assert.Throws<ArgumentOutOfRangeException>(() => LifeMath.Chance(double.NaN, 1, 360));
            Assert.Throws<ArgumentOutOfRangeException>(() => LifeMath.Chance(.1, -1, 360));
        }

        [Test]
        public void AnExpectedChildReservesExactlyOneBedAndGetsItsOwnIdentityOnTheDueDay()
        {
            var rules = Calm();
            rules.GrowthPerYear = 100;
            var town = World(rules, Parents());
            town.AdvanceTo(15, 15);
            Assert.AreEqual(1, town.Census(1).ReservedBirths);
            Assert.AreEqual(13, town.Census(1).FreeBeds);
            Assert.AreEqual(2, town.Living);
            var next = PopulationDirector.Restore(Session, town.Capture());
            town.AdvanceTo(23, 8);
            next.AdvanceTo(23, 8);
            Same(town, next);
            Assert.AreEqual(3, town.Living);
            Assert.AreEqual(1, town.Census(1).Births);
            var baby = town.At(2);
            Assert.AreEqual(5, baby.ParentA);
            Assert.AreEqual(6, baby.ParentB);
            Assert.AreEqual(5, baby.Guardian);
            Assert.AreEqual(0, baby.AgeDays);
            Assert.False(baby.HasJob);
            Assert.AreEqual(0, town.Census(1).ReservedBirths);
            Assert.AreEqual(13, town.Census(1).FreeBeds);
            town.AdvanceTo(90, 90);
            Assert.AreEqual(1, town.Census(1).Births);
        }

        [TestCase("room")]
        [TestCase("job")]
        [TestCase("permission")]
        [TestCase("story")]
        [TestCase("pending")]
        [TestCase("capacity")]
        public void ATargetNeverOverridesFamilyConsentOrResourceLimits(string gate)
        {
            var r = Calm();
            r.GrowthPerYear = 100;
            var pair = Parents();
            if (gate == "permission") pair[0].Permissions &= ~LifePermissions.FamilyGrowth;
            if (gate == "pending") pair[1].Unsettled = true;
            if (gate == "story") pair[1].StoryProtected = true;
            if (gate == "capacity") r.RosterLimit = 2;
            var town = World(r, pair);
            var z = Zone(1);
            if (gate == "room") z.Beds = 2;
            if (gate == "job") z.Jobs = 0;
            town.SetCapacity(z);
            town.AdvanceTo(60, 60);
            Assert.AreEqual(2, town.Count);
            Assert.AreEqual(0, town.Census(1).ReservedBirths);
            Assert.AreEqual(0, town.Census(1).Births);
            if (gate == "capacity") Assert.Greater(town.UnmetGrowth, 0);
        }

        [Test]
        public void AChildEntersWorkOnlyAfterMaturityAndEldersReleaseTheirPosition()
        {
            var guardian = Person(2, 64);
            guardian.AgeDays += 59;
            var teen = Person(3, 17);
            teen.Guardian = 2;
            teen.AgeDays += 59;
            var young = Person(4, 11);
            young.AgeDays += 59;
            young.Guardian = 2;
            var town = World(Calm(), guardian, teen, young);
            Assert.AreEqual(1, town.Inspect(1, 7).UpcomingRetirements);
            Assert.AreEqual(1, town.Inspect(1, 7).UpcomingWorkers);
            town.AdvanceTo(1, 1);
            Assert.AreEqual(1, town.Census(1).Retired);
            Assert.False(town.Find(2).HasJob);
            Assert.False(town.Find(3).HasJob);
            Assert.AreEqual(0, town.Find(3).Guardian);
            Assert.AreEqual(LifeStage.Youth, town.Find(4).Stage(town.Rules));
            town.AdvanceTo(2, 1);
            Assert.True(town.Find(3).HasJob);
            Assert.False(town.Find(4).HasJob);
            Same(town, PopulationDirector.Restore(Session, town.Capture()));
        }

        [Test]
        public void IllnessCanInterruptWorkAndRequiresConvalescence()
        {
            var r = Calm();
            r.IllnessPerYear = 100;
            r.RecoveryDays = 1;
            r.ConvalescenceDays = 4;
            var town = World(r, Person(9));
            for (int t = 1; t <= 40 && town.Find(9).Health == Wellbeing.Well; t++) town.AdvanceTo(t, 1);
            Assert.AreEqual(Wellbeing.Ill, town.Find(9).Health);
            Assert.False(town.Find(9).HasJob);
            for (int i = 0; i < 35 && town.Find(9).Health == Wellbeing.Ill; ++i) town.AdvanceTo(town.Day + 1, 1);
            Assert.AreEqual(Wellbeing.Convalescing, town.Find(9).Health);
            long due = town.Find(9).WellAt;
            var restored = PopulationDirector.Restore(Session, town.Capture());
            Assert.False(restored.AdvanceTo(due, 1));
            Assert.False(restored.Find(9).HasJob);
            restored.AdvanceTo(due, 4);
            Assert.AreEqual(Wellbeing.Well, restored.Find(9).Health);
            Assert.AreEqual(1, restored.Census(1).Recoveries);
        }

        [Test]
        public void ResponsibleAdultTransfersCareAndCannotReappear()
        {
            var r = Calm();
            r.ElderMortalityAt65 = 100;
            r.DoublingYears = 1;
            var child = Person(8, 6);
            child.Guardian = 1;
            var old = Person(1, 88);
            var caretaker = Person(5);
            var town = World(r, old, child, caretaker);
            town.AdvanceTo(1, 1);
            Assert.False(town.Find(1).Alive);
            Assert.AreEqual(5, town.Find(8).Guardian);
            var restored = PopulationDirector.Restore(Session, town.Capture());
            restored.AdvanceTo(30, 30);
            Assert.AreEqual(1, restored.Census(1).Deaths);
            Assert.AreEqual(2, restored.Living);
            Assert.False(restored.Hold(1, true));
        }

        [Test]
        public void StoryRolesEscrowAndSoleCaregiversCannotBeRemovedToHitTarget()
        {
            var r = Calm();
            r.ElderMortalityAt65 = 100;
            r.DoublingYears = 1;
            var story = Person(1, 84);
            story.StoryProtected = true;
            var held = Person(2, 84, 2);
            held.Unsettled = true;
            var kid = Person(4, 9, 3);
            kid.Guardian = 3;
            var town = World(r, story, held, Person(3, 88, 3), kid);
            town.SetCapacity(Zone(1, 0));
            town.AdvanceTo(40, 40);
            Assert.AreEqual(4, town.Living);
            Assert.Greater(town.DeferredDeaths, 0);
            Assert.AreEqual(story.AgeDays, town.Find(1).AgeDays);
            Assert.True(town.Hold(2, false));
            town.AdvanceTo(41, 1);
            Assert.AreEqual(3, town.Living);
            Assert.AreEqual(3, town.Find(4).Guardian);
        }

        private static PopulationDirector Crossing(bool open = true, int seats = 3, bool bound = false, int beds = 3)
        {
            var r = Calm();
            r.LeavingPerYear = 100;
            var family = Parents();
            family[0].Unsettled = bound;
            var zone = Zone(1, 0);
            zone.PayIndex = zone.Safety = 0;
            return new PopulationDirector(Session, 13, r, family, new[] {zone, Zone(2, beds)},
                new[] {new TravelCorridor { From = 1, To = 2, Days = 5, SeatsPerReview = seats, Open = open }});
        }

        [Test]
        public void HouseholdTravelRetainsSourceCountAndReservesTheDestinationUntilCrossing()
        {
            var town = Crossing();
            town.AdvanceTo(15, 15);
            Assert.AreEqual(2, town.Census(1).Residents);
            Assert.AreEqual(2, town.Census(1).Departing);
            Assert.AreEqual(0, town.Census(2).Residents);
            Assert.AreEqual(2, town.Census(2).ReservedArrivals);
            Assert.AreEqual(1, town.Census(2).FreeBeds);
            Assert.False(town.Hold(6, true));
            Assert.True(town.SetRoute(1, 2, false));
            var loaded = PopulationDirector.Restore(Session, town.Capture());
            loaded.AdvanceTo(19, 4);
            Assert.AreEqual(1, loaded.Find(6).District);
            loaded.AdvanceTo(20, 1);
            Assert.AreEqual(2, loaded.Find(6).District);
            Assert.AreEqual(2, loaded.Find(5).District);
            Assert.AreEqual(0, loaded.Census(1).Residents);
            Assert.AreEqual(2, loaded.Census(1).Departures);
            Assert.AreEqual(2, loaded.Census(2).Arrivals);
            Assert.AreEqual(0, loaded.Census(2).ReservedArrivals);
            Assert.AreEqual(2, loaded.Living);
            Same(loaded, PopulationDirector.Restore(Session, loaded.Capture()));
        }

        [TestCase(false, 3, false, 3)]
        [TestCase(true, 1, false, 3)]
        [TestCase(true, 3, true, 3)]
        [TestCase(true, 3, false, 1)]
        public void NoSilentSplittingOrBorrowedBed(bool open, int seats, bool held, int beds)
        {
            var town = Crossing(open, seats, held, beds);
            town.AdvanceTo(58, 58);
            Assert.AreEqual(2, town.Census(1).Residents);
            Assert.AreEqual(0, town.Census(2).ReservedArrivals);
        }

        [Test]
        public void CreditsAreLimitedAndClosingCapacityStopsNewMigration()
        {
            var sim = Crossing();
            sim.AdvanceTo(14, 14);
            var s = sim.Supply(2);
            s.IntakeClosed = true;
            sim.SetCapacity(s);
            Assert.AreEqual(0, sim.Inspect(2, 30).Recruitable);
            sim.AdvanceTo(30, 16);
            Assert.AreEqual(0, sim.Census(2).Arrivals);
            Assert.AreEqual(0, sim.Census(2).OfferCredit);
            s.IntakeClosed = false;
            sim.SetCapacity(s);
            sim.AdvanceTo(45, 15);
            Assert.AreEqual(2, sim.Census(2).ReservedArrivals);
        }

        [Test]
        public void NeighboursMayBecomeFriendsAndShareAHomeButOnlyWithMutualPermission()
        {
            var r = Calm();
            r.FormationPerYear = 100;
            var a = Person(21, 24, 1);
            var b = Person(22, 27, 2);
            var world = World(r, a, b);
            var start = world.HelpWillingness(21, 22);
            for (int day = 1; day <= 6; ++day)
            {
                world.AdvanceTo(day, 1);
                foreach (var x in new[] { (21L, 22L), (22L, 21L) })
                {
                    var exchange = new SocialExchange(world.LastExchange + 1, day, x.Item1, x.Item2, SocialAct.Help, 93);
                    Assert.AreEqual(SocialResult.Recorded, world.Observe(exchange));
                }
            }
            Assert.True(world.Relation(21, 22).Friend);
            Assert.Greater(world.HelpWillingness(21, 22), start);
            var declined = PopulationDirector.Restore(Session, world.Capture());
            Assert.True(declined.Hold(22, true));
            declined.AdvanceTo(15, 10);
            Assert.AreNotEqual(declined.Find(21).Household, declined.Find(22).Household);
            world.AdvanceTo(15, 10);
            Assert.AreEqual(22, world.Find(21).Partner);
            Assert.AreEqual(21, world.Find(22).Partner);
            Assert.AreEqual(world.Find(21).Household, world.Find(22).Household);
            Same(world, PopulationDirector.Restore(Session, world.Capture()));
        }

        [Test]
        public void AConfirmedContactCanBeOutsideTheNeighbourhoodWindow()
        {
            var rules = Calm();
            rules.FormationPerYear = 100;
            var roster = new LifeRecord[32];
            for (int i = 0; i < roster.Length; i++) roster[i] = Person(200 + i, 29, 100 + i);
            var w = new PopulationDirector(Session, 76, rules, roster, new[] { Zone(1, 32) }, Array.Empty<TravelCorridor>());
            Assert.AreEqual(SocialResult.Recorded, w.Observe(new SocialExchange(1, 0, 200, 216, SocialAct.Help, 100)));
            Assert.AreEqual(SocialResult.Recorded, w.Observe(new SocialExchange(2, 0, 216, 200, SocialAct.Help, 100)));
            w.AdvanceTo(15, 15);
            Assert.AreEqual(216, w.Find(200).Partner);
            Assert.AreEqual(200, w.Find(216).Partner);
            Same(w, PopulationDirector.Restore(Session, w.Capture()));
        }

        [TestCase(10, 30)]
        [TestCase(20, 31)]
        [TestCase(30, 31)]
        public void NoAutomaticCoupleAmongGrandparentsUnclesOrFirstCousins(int first, int second)
        {
            var r = Calm();
            r.FormationPerYear = 100;
            var a = Person(20, 42, 2);
            var b = Person(21, 43, 3);
            a.ParentA = b.ParentA = 10;
            a.ParentB = b.ParentB = 11;
            var x = Person(30, 21, 4);
            var y = Person(31, 22, 5);
            x.ParentA = a.Id;
            x.ParentB = 22;
            y.ParentA = b.Id;
            y.ParentB = 23;
            var w = World(r, Person(10, 63, 1), Person(11, 64, 1), a, b, Person(22, 42, 2), Person(23, 44, 3), x, y);
            w.Observe(new SocialExchange(1, 0, first, second, SocialAct.Help, 100));
            w.Observe(new SocialExchange(2, 0, second, first, SocialAct.Help, 100));
            w.AdvanceTo(15, 15);
            Assert.Zero(w.Find(first).Partner);
            Assert.Zero(w.Find(second).Partner);
            var save = w.Capture();
            int m = Array.FindIndex(save.People, p => p.Id == first);
            int n = Array.FindIndex(save.People, p => p.Id == second);
            save.People[m].Partner = second;
            save.People[n].Partner = first;
            save.People[m].Household = save.People[n].Household;
            Assert.Throws<ArgumentException>(() => PopulationDirector.Restore(Session, save));
        }

        [Test]
        public void AbsentFriendsDoNotAffectJudgementAtASharedStreetLocation()
        {
            var w = Crossing();
            for (int i = 0; i < 100 && w.Census(1).Departing == 0; i++) w.AdvanceTo(w.Day + 1, 1);
            Assert.Greater(w.Census(1).Departing, 0);
            var first = w.At(0);
            var second = w.At(1);
            Assert.True(first.Travelling);
            var note = new WorldIncident(Session, 1, 1, 0, 10, 1, 5, IncidentPhase.Began, IncidentTraits.Violence,
                default, 6, 7, 32, new[] { new IncidentParticipant(second.Id, injury: IncidentInjury.Wounded) });
            Assert.AreEqual(WitnessOptions.None, w.KnownPeople(first.Id, note, true));
        }

        [Test]
        public void KnowingTheVictimAffectsJudgementOnlyWhenThePersonIsIdentifiable()
        {
            var town = World(Calm(), Person(2), Person(3));
            var incident = new WorldIncident(Session, 1, 1, 0, 10, 1, 5, IncidentPhase.Began, IncidentTraits.Violence,
                default, 6, 7, 32, new[] { new IncidentParticipant(3, injury: IncidentInjury.Wounded) });
            Assert.AreEqual(WitnessOptions.None, town.KnownPeople(2, incident, false));
            var option = town.KnownPeople(2, incident, true);
            Assert.AreEqual(WitnessOptions.FriendlyVictim, option);
            Assert.Zero((int)(option & (WitnessOptions.CanIntervene | WitnessOptions.AidReachable)));
            Assert.AreEqual(WitnessOptions.None, town.KnownPeople(3, incident, true));
        }

        [Test]
        public void CapacitySignalsAreAdvisoryAndDoNotOverwriteCurrentPeople()
        {
            var world = World(Calm(), Person(8), Person(9), Person(10));
            var supply = Zone(1, 1);
            world.SetCapacity(supply);
            var before = world.Capture();
            var status = world.Inspect(1, 30);
            Assert.AreEqual(2, status.HousingGap);
            Assert.AreEqual(4, status.MealGap);
            Assert.AreEqual(8, status.WaterGap);
            Assert.AreEqual(2, status.JobGap);
            Assert.AreEqual(0, status.Recruitable);
            Assert.AreEqual(0, status.NaturalExposure);
            Same(world, PopulationDirector.Restore(Session, before));
            world.AdvanceTo(1, 1);
            var actual = world.Census(1);
            Assert.AreEqual(3, actual.Residents);
            Assert.AreEqual(1, actual.Workers);
            Assert.AreEqual(2, actual.ServedMeals);
            Assert.AreEqual(4, actual.ServedWater);
            Assert.AreEqual(3, actual.Hungry);
            Assert.AreEqual(2, actual.Unhoused);
        }

        [Test]
        public void ReceiptModeRejectsUnfundedFoodAndMissingRowsWithoutMutatingState()
        {
            var town = new PopulationDirector(Session, 7, Calm(), Parents(), new[] { Zone(1, 1, true) },
                Array.Empty<TravelCorridor>());
            var a = new LivingReceipt { Person = 5, Worked = true, HasShelter = true, Meals = 2, Water = 4 };
            var b = new LivingReceipt { Person = 6, Meals = 1 };
            Assert.Throws<InvalidOperationException>(() => town.AdvanceTo(1, 1));
            Assert.Throws<ArgumentException>(() => town.AdvanceSettledDay(1, new[] { a }));
            Assert.Throws<ArgumentException>(() => town.AdvanceSettledDay(1, new[] { a, a }));
            Assert.Throws<ArgumentException>(() => town.AdvanceSettledDay(1, new[] { a, b }));
            Assert.AreEqual(0, town.Day);
            Assert.AreEqual(0, town.LastEvent);
            b.Meals = 0;
            town.AdvanceSettledDay(1, new[] { b, a });
            var report = town.Census(1);
            Assert.AreEqual(1, report.ConfirmedShifts);
            Assert.AreEqual(2, report.MealsDelivered);
            Assert.AreEqual(4, report.WaterDelivered);
            Assert.AreEqual(1, report.Hungry);
            Assert.Greater(town.Find(6).Strain, town.Find(5).Strain);
            Assert.Throws<ArgumentException>(() => town.AdvanceSettledDay(1, new[] { a, b }));
            Same(town, PopulationDirector.Restore(Session, town.Capture()));
        }

        [TestCase("duplicate")]
        [TestCase("guardian")]
        [TestCase("unknown")]
        [TestCase("clock")]
        [TestCase("census")]
        [TestCase("route")]
        [TestCase("paired")]
        [TestCase("trace")]
        [TestCase("reserve")]
        [TestCase("missing")]
        public void ACorruptWorldCannotReplaceTheLivePopulation(string damage)
        {
            var town = Crossing();
            town.AdvanceTo(15, 15);
            var save = town.Capture();
            switch (damage)
            {
                case "duplicate": save.People[1].Id = save.People[0].Id; break;
                case "guardian": save.People[0].Guardian = 6; break;
                case "unknown": save.People[0].District = 99; break;
                case "clock": save.Day = 100; break;
                case "census": save.Census[0].Arrivals++; break;
                case "route": save.Routes = Array.Empty<TravelCorridor>(); break;
                case "paired": save.People[0].Partner = 0; break;
                case "trace": save.Recent[0].Number++; break;
                case "reserve": save.Census[1].ReservedArrivals--; break;
                case "missing": save.Social = null; break;
            }
            Assert.Throws<ArgumentException>(() => PopulationDirector.Restore(Session, save));
            Assert.Throws<ArgumentException>(() => PopulationDirector.Restore(Session + 1, town.Capture()));
            Assert.AreEqual(15, town.Day);
            Assert.AreEqual(2, town.Census(2).ReservedArrivals);
        }

        [Test]
        public void BoundedCalendarCatchUpMatchesSmallStepsAndReorderedSaveEvenDuringTransitions()
        {
            var r = Calm();
            r.HistoryLimit = 8;
            r.GrowthPerYear = 80;
            r.AnnualMeetings = 26;
            r.IllnessPerYear = 1.7;
            r.ElderMortalityAt65 = .02;
            var rows = Parents();
            var a = World(r, rows);
            Array.Reverse(rows);
            var b = World(r, rows);
            while (!a.AdvanceTo(1200, 7))
            {
                Assert.AreEqual(0, a.Day % 7);
                if (a.Day % 91 == 0)
                {
                    var history = a.Capture();
                    Array.Reverse(history.People);
                    a = PopulationDirector.Restore(Session, history);
                }
            }
            for (int i = 0; i < 1200; i++)
            {
                b.AdvanceTo(i + 1, 1);
                _ = b.Inspect(1, 15);
            }
            Same(a, b);
            Assert.Greater(a.LastEvent, 8);
            Assert.AreEqual(8, a.Capture().Recent.Length);
            Assert.False(a.TryEvent(a.LastEvent - 8, out _));
            Assert.True(a.TryEvent(a.LastEvent, out var last));
            Assert.AreEqual(a.LastEvent, last.Number);
            Assert.Throws<ArgumentOutOfRangeException>(() => a.AdvanceTo(1199, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => a.AdvanceTo(1201, 0));
        }
    }
}
