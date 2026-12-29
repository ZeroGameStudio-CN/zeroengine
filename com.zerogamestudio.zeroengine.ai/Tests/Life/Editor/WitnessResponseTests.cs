using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    [TestFixture]
    public sealed class WitnessResponseTests
    {
        private const WitnessOptions Street = WitnessOptions.HasExit | WitnessOptions.HasCover |
            WitnessOptions.WatchingPlace | WitnessOptions.CanInspect | WitnessOptions.RecognisesPeople;
        private static readonly IncidentPoint Forward = new IncidentPoint(1, 0, 0);
        private static readonly WitnessView View = new WitnessView(1, default, Forward);
        private static readonly ReactionRules Rules = new ReactionRules();
        private static readonly IncidentParticipant Injured = new IncidentParticipant(410, 7, IncidentInjury.Wounded);
        private static readonly IncidentParticipant Deceased = new IncidentParticipant(630, 7, IncidentInjury.Dead);
        private static readonly IncidentParticipant Aggressor = new IncidentParticipant(310, 3, instigator: true);

        private sealed class ObservationFixture : IIncidentConditions
        {
            internal WitnessOptions Options = Street;
            internal int Light = 100, Sound = 100, Queries;
            public WitnessConditions Read(in WitnessProfile witness, in WitnessView view, WorldIncident incident)
            {
                Queries++;
                return new WitnessConditions(Light, Sound, Options);
            }
        }

        private static WitnessProfile Person(long id = 1, WitnessRole role = WitnessRole.Civilian,
            int courage = 48, int interest = 62, int empathy = 51, int duty = 33, int cheer = 48, int faction = 2,
            float sight = 21, float hearing = 25) =>
            new WitnessProfile(id, role, faction, courage, interest, empathy, duty, cheer, sight, hearing, .34f);

        private static WorldIncident Event(IncidentTraits traits = IncidentTraits.Exhibition, int threat = 8,
            long id = 1, long revision = 1, IncidentPhase phase = IncidentPhase.Began,
            long tick = 0, long expires = 2000, float x = 3, int region = 1, IncidentParticipant[] people = null,
            int kind = 5, float y = 0, float z = 0) =>
            new WorldIncident(1, id, revision, tick, expires, region, kind, phase, traits,
                new IncidentPoint(x, y, z), 18, 24, threat, people);

        private static IncidentInbox Inbox(params WorldIncident[] facts)
        {
            var box = new IncidentInbox(1, facts.Length + 4);
            foreach (var e in facts) Assert.AreEqual(IncidentReceipt.Accepted, box.Observe(e, e.OccurredAt));
            return box;
        }

        private static ReactionIntent Respond(WitnessProfile who, WorldIncident fact, WitnessOptions options = Street,
            int light = 100, int sound = 100)
        {
            var mind = new WitnessResponse(1, who, Rules);
            var box = Inbox(fact);
            var scene = new ObservationFixture { Options = options, Light = light, Sound = sound };
            var first = mind.Advance(0, box, View, scene);
            Assert.AreEqual(WitnessAction.None, first.Action);
            Assert.Greater(first.NextReview, 0);
            return mind.Advance(40, box, View, scene);
        }

        [TestCase(1, 56, 50, WitnessRole.Civilian, WitnessAction.Watch)]
        [TestCase(2, 56, 80, WitnessRole.Civilian, WitnessAction.Cheer)]
        [TestCase(3, 20, 10, WitnessRole.Civilian, WitnessAction.Orient)]
        [TestCase(4, 98, 91, WitnessRole.OnDuty, WitnessAction.Orient)]
        public void DemonstrationUsesPersonalityAndShift(long id, int curiosity, int cheer, WitnessRole role, WitnessAction expected)
        {
            Assert.AreEqual(expected, Respond(Person(id, role, interest: curiosity, cheer: cheer), Event()).Action);
        }

        [Test]
        public void BystandersMakeSpaceOnlyIfTheyBlockAndCanStepAside()
        {
            Assert.AreEqual(WitnessAction.MakeRoom, Respond(Person(), Event(), Street | WitnessOptions.InTheWay).Action);
            Assert.AreEqual(WitnessAction.Orient, Respond(Person(), Event(), WitnessOptions.InTheWay).Action);
            Assert.AreEqual(WitnessAction.Watch, Respond(Person(), Event()).Action);
        }

        [Test]
        public void DeathAtLowReportedThreatStillTriggersDivergentResponses()
        {
            var incident = Event(IncidentTraits.Offence | IncidentTraits.Violence, 7,
                people: new[] { Aggressor, Deceased });
            var offers = Street | WitnessOptions.CanReport | WitnessOptions.CanIntervene;
            Assert.AreEqual(WitnessAction.Hide, Respond(Person(courage: 12), incident, offers).Action);
            Assert.AreEqual(WitnessAction.Flee, Respond(Person(), incident, offers).Action);
            Assert.AreEqual(WitnessAction.Report, Respond(Person(courage: 67, duty: 80), incident, offers).Action);
            Assert.AreEqual(WitnessAction.Intervene,
                Respond(Person(role: WitnessRole.Keeper, courage: 90, duty: 80), incident, offers).Action);
            Assert.AreEqual(WitnessAction.Flee,
                Respond(Person(role: WitnessRole.Keeper, courage: 90, duty: 80), incident, Street).Action);
            Assert.AreEqual(WitnessAction.Orient, Respond(Person(), incident, WitnessOptions.None).Action);
        }

        [Test]
        public void AllegianceAndPermissionMustBothSupportIntervention()
        {
            var offence = Event(IncidentTraits.Violence, 56, people: new[] { Aggressor, Injured });
            var fighter = Person(role: WitnessRole.Defender, courage: 90, faction: 7);
            var neutral = Person(role: WitnessRole.Defender, courage: 90, faction: 5);
            const WitnessOptions allowed = Street | WitnessOptions.CanIntervene;
            Assert.AreEqual(WitnessAction.Intervene, Respond(fighter, offence, allowed).Action);
            Assert.AreNotEqual(WitnessAction.Intervene, Respond(fighter, offence, Street).Action);
            Assert.AreNotEqual(WitnessAction.Intervene, Respond(neutral, offence, allowed).Action);
            Assert.AreEqual(WitnessAction.Intervene, Respond(neutral, offence, allowed | WitnessOptions.HostileInstigator).Action);
            Assert.AreNotEqual(WitnessAction.Intervene, Respond(fighter, offence, allowed & ~WitnessOptions.RecognisesPeople).Action);
        }

        [Test]
        public void ARecognisedReachableCasualtyIsOnlyAnAidRequestAndDoesNotAlterTheEvent()
        {
            var medic = Person(role: WitnessRole.Medic, courage: 72, faction: 7);
            var accident = Event(IncidentTraits.Hazard, 21,
                people: new[] { new IncidentParticipant(10, 2, IncidentInjury.Wounded), Injured, Deceased });
            var safe = Event(IncidentTraits.Hazard, 21,
                people: new[] { new IncidentParticipant(10, 2, IncidentInjury.Wounded), Injured });
            Assert.AreNotEqual(WitnessAction.Rescue, Respond(medic, accident, Street | WitnessOptions.AidReachable).Action);
            var aid = Respond(medic, safe, Street | WitnessOptions.AidReachable);
            Assert.AreEqual(WitnessAction.Rescue, aid.Action);
            Assert.True(aid.RequestsAuthority);
            Assert.AreEqual(Injured.Id, aid.Patient);
            Assert.AreNotEqual(WitnessAction.Rescue, Respond(medic, safe).Action);
            Assert.AreEqual(2, safe.Wounded);
        }

        [Test]
        public void BehindAnOpaqueWallOnlySoundCanReachTheObserver()
        {
            var who = Person(role: WitnessRole.Keeper | WitnessRole.Medic, courage: 98, duty: 97, faction: 7);
            var murder = Event(IncidentTraits.Violence | IncidentTraits.Offence, 88, people: new[] { Aggressor, Deceased, Injured });
            var options = Street | WitnessOptions.CanReport | WitnessOptions.CanIntervene | WitnessOptions.AidReachable;
            var impression = IncidentSenses.Perceive(who, View, murder, new WitnessConditions(0, 100, options));
            Assert.AreEqual(IncidentEvidence.Sound, impression.Evidence);
            Assert.AreEqual(0, impression.Deaths);
            Assert.AreEqual(0, impression.Wounded);
            Assert.AreEqual(0, impression.Patient);
            Assert.AreEqual(IncidentTraits.None, impression.Traits);
            Assert.False(impression.FriendlyVictim || impression.HostileInstigator);
            var heard = Respond(who, murder, options, 0);
            Assert.False(heard.RequestsAuthority);
            Assert.AreEqual(WitnessAction.Flee, heard.Action);
            Assert.AreEqual(WitnessAction.None, Respond(who, murder, options, 0, 0).Action);
            Assert.AreEqual(WitnessAction.Orient, Respond(who, Event(), Street, 0, 100).Action);
        }

        [Test]
        public void DistanceSightConeRegionAndAcousticAttenuationAreIndependent()
        {
            var who = Person();
            Assert.AreEqual(WitnessAction.None, Respond(who, Event(x: -4), Street, 100, 0).Action);
            Assert.AreEqual(WitnessAction.Orient, Respond(who, Event(x: -4)).Action);
            Assert.AreEqual(WitnessAction.None, Respond(who, Event(x: 3, y: 27)).Action);
            Assert.AreEqual(WitnessAction.None, Respond(who, Event(x: 11), Street, 20, 40).Action);
            Assert.AreEqual(WitnessAction.None, Respond(who, Event(region: 2)).Action);
            Assert.AreEqual(WitnessAction.None, Respond(Person(sight: 2, hearing: 2), Event()).Action);
            Assert.AreEqual(WitnessAction.Orient, Respond(who, Event(x: 22)).Action);
            Assert.AreEqual(WitnessAction.Watch, Respond(who, Event(x: 18)).Action);
            Assert.AreEqual(WitnessAction.None, Respond(Person(sight: 0, hearing: 0), Event(x: 0)).Action);
        }

        [Test]
        public void AConfirmedEvacuationWarningCarriesNoIdentityAndUsesACoverFallback()
        {
            var blind = Person(sight: 0, hearing: 0);
            var fact = Event(IncidentTraits.Evacuate | IncidentTraits.Violence, 97, people: new[] { Injured });
            var warned = Respond(blind, fact, Street | WitnessOptions.EvacuationWarning);
            Assert.AreEqual(WitnessAction.Evacuate, warned.Action);
            Assert.AreEqual(IncidentEvidence.Warning, warned.Evidence);
            Assert.AreEqual(0, warned.Patient);
            Assert.AreEqual(WitnessAction.Hide, Respond(blind, fact,
                WitnessOptions.EvacuationWarning | WitnessOptions.HasCover).Action);
            Assert.AreEqual(WitnessAction.None, Respond(blind, fact, Street).Action);
        }

        [TestCase(IncidentTraits.Hazard, 82, WitnessAction.Flee)]
        [TestCase(IncidentTraits.Hazard, 99, WitnessAction.Evacuate)]
        [TestCase(IncidentTraits.Offence, 23, WitnessAction.Report)]
        [TestCase(IncidentTraits.Offence | IncidentTraits.Pursuit, 53, WitnessAction.Report)]
        [TestCase(IncidentTraits.Violence | IncidentTraits.Evacuate, 86, WitnessAction.Evacuate)]
        public void TraitsSupportOtherSourcesWithoutDispatchByKind(IncidentTraits traits, int threat, WitnessAction expected)
        {
            var who = Person(duty: 88);
            Assert.AreEqual(expected, Respond(who, Event(traits, threat, kind: 111), Street | WitnessOptions.CanReport).Action);
            Assert.AreEqual(expected, Respond(who, Event(traits, threat, kind: 4471), Street | WitnessOptions.CanReport).Action);
        }

        [Test]
        public void ParticipantsAndSilentObserversCannotAcquireBystanderControl()
        {
            var brawl = Event(IncidentTraits.Violence, 82, people: new[] { Aggressor });
            Assert.AreEqual(WitnessAction.None, Respond(Person(Aggressor.Id), brawl).Action);
            var mind = new WitnessResponse(1, Person(), Rules);
            var view = new WitnessView(1, default, Forward, mayInterrupt: false);
            var field = Inbox(brawl);
            var local = new ObservationFixture();
            var first = mind.Advance(0, field, view, local);
            Assert.AreEqual(WitnessPhase.Noticing, first.Phase);
            Assert.AreEqual(WitnessAction.None, mind.Advance(40, field, view, local).Action);
            Assert.AreEqual(WitnessAction.Flee, mind.Advance(80, field, View, local).Action);
            var joined = Event(IncidentTraits.Violence, 82, revision: 2, phase: IncidentPhase.Changed, tick: 90,
                people: new[] { Aggressor, new IncidentParticipant(1) });
            field.Observe(joined, 90);
            Assert.AreEqual(WitnessPhase.Routine, mind.Advance(90, field, View, local).Phase);
        }

        [Test]
        public void NewThreatWinsIndependentOfPublicationOrderAndStaleInputCannotRestartAttention()
        {
            var show = Event();
            var fire = Event(IncidentTraits.Hazard, 98, 3);
            var near = Event(IncidentTraits.Hazard, 98, 2);
            foreach (var input in new[] { Inbox(fire, near, show), Inbox(near, show, fire), Inbox(show, fire, near) })
            {
                var mind = new WitnessResponse(1, Person(), Rules);
                var local = new ObservationFixture();
                var pending = mind.Advance(0, input, View, local);
                Assert.AreEqual(2, pending.Incident);
                var active = mind.Advance(pending.NextReview, input, View, local);
                Assert.AreEqual(WitnessAction.Evacuate, active.Action);
                var repeated = mind.Advance(pending.NextReview, input, View, local);
                Assert.AreEqual(active.Sequence, repeated.Sequence);
                Assert.False(repeated.Changed);
                Assert.Throws<ArgumentException>(() => mind.Advance(0, input, View, local));
                Assert.Throws<ArgumentException>(() => mind.Advance(30, new IncidentInbox(9, 1), View, local));
            }
        }

        [Test]
        public void EscalationStopsCheeringBeforeStaggeredEscapeAndPreventsDuplicateRequests()
        {
            var input = Inbox(Event());
            var mind = new WitnessResponse(1, Person(cheer: 94, duty: 80, courage: 70), Rules);
            var local = new ObservationFixture { Options = Street | WitnessOptions.CanReport };
            var pending = mind.Advance(0, input, View, local);
            Assert.AreEqual(WitnessAction.Cheer, mind.Advance(pending.NextReview, input, View, local).Action);
            var crime = Event(IncidentTraits.Violence | IncidentTraits.Offence, 78, revision: 2,
                phase: IncidentPhase.Changed, tick: 40);
            input.Observe(crime, 40);
            var alarm = mind.Advance(40, input, View, local);
            Assert.AreEqual(WitnessPhase.Noticing, alarm.Phase);
            Assert.AreEqual(WitnessAction.None, alarm.Action);
            Assert.Greater(alarm.NextReview, 40);
            var call = mind.Advance(alarm.NextReview, input, View, local);
            Assert.True(call.Changed && call.RequestsAuthority);
            Assert.AreEqual(WitnessAction.Report, call.Action);
            Assert.AreEqual(IncidentReceipt.Duplicate, input.Observe(crime, 60));
            input.Observe(Event(IncidentTraits.Violence | IncidentTraits.Offence, 77, revision: 3,
                phase: IncidentPhase.Changed, tick: 61), 61);
            var duplicate = mind.Advance(61, input, View, local);
            Assert.False(duplicate.Changed);
            Assert.AreEqual(call.Sequence, duplicate.Sequence);
            local.Options &= ~WitnessOptions.CanReport;
            var refused = mind.Advance(62, input, View, local);
            Assert.False(refused.RequestsAuthority);
            Assert.AreEqual(WitnessAction.Flee, refused.Action);
        }

        [Test]
        public void EndingIsNotAResetAndAReplanMustBeConfirmedByTheCurrentOwner()
        {
            var input = Inbox(Event(IncidentTraits.Violence, 79));
            var mind = new WitnessResponse(1, Person(), Rules);
            var local = new ObservationFixture();
            mind.Advance(0, input, View, local);
            Assert.AreEqual(WitnessAction.Flee, mind.Advance(30, input, View, local).Action);
            input.Observe(Event(IncidentTraits.Violence, 0, revision: 2, phase: IncidentPhase.Ended,
                tick: 50, people: new[] { Deceased }), 50);
            var delay = mind.Advance(50, input, View, local);
            Assert.AreEqual(WitnessPhase.Assessing, delay.Phase);
            Assert.Greater(delay.NextReview, 50);
            var check = mind.Advance(delay.NextReview, input, View, local);
            Assert.AreEqual(WitnessAction.Inspect, check.Action);
            var settle = mind.Advance(check.NextReview, input, View, local);
            Assert.AreEqual(WitnessPhase.Recovering, settle.Phase);
            Assert.Greater(settle.NextReview, check.NextReview);
            var held = new WitnessView(1, default, Forward, mayResume: false);
            Assert.AreEqual(WitnessPhase.Recovering, mind.Advance(settle.NextReview, input, held, local).Phase);
            var offer = mind.Advance(settle.NextReview + 9, input, View, local);
            Assert.AreEqual(WitnessAction.Replan, offer.Action);
            Assert.False(mind.ConfirmReplan(settle.Sequence));
            Assert.False(mind.Advance(settle.NextReview + 10, input, View, local).Changed);
            Assert.True(mind.ConfirmReplan(offer.Sequence));
            Assert.False(mind.ConfirmReplan(offer.Sequence));
            Assert.AreEqual(WitnessPhase.Routine, mind.Advance(settle.NextReview + 11, input, View, local).Phase);
        }

        [Test]
        public void ASecondIncidentCancelsAnOldReplanAndSightLossDoesNotImmediatelyReverseFlight()
        {
            var input = Inbox(Event(IncidentTraits.Hazard, 76));
            var mind = new WitnessResponse(1, Person(), Rules);
            var local = new ObservationFixture();
            mind.Advance(0, input, View, local);
            var running = mind.Advance(40, input, View, local);
            local.Light = local.Sound = 0;
            Assert.AreEqual(running.Sequence, mind.Advance(41, input, View, local).Sequence);
            var lost = mind.Advance(70, input, View, local);
            Assert.AreEqual(WitnessPhase.Recovering, lost.Phase);
            var replan = mind.Advance(lost.NextReview, input, View, local);
            Assert.AreEqual(WitnessAction.Replan, replan.Action);
            long next = lost.NextReview + 2;
            local.Light = 100;
            input.Observe(Event(IncidentTraits.Evacuate, 99, 2, tick: next), next);
            var second = mind.Advance(next, input, View, local);
            Assert.False(mind.ConfirmReplan(replan.Sequence));
            Assert.AreEqual(2, second.Incident);
            Assert.AreEqual(WitnessAction.Evacuate, mind.Advance(second.NextReview, input, View, local).Action);
        }

        [Test]
        public void UnseenClosureWithdrawalAndExpirationDoNotCreateKnowledge()
        {
            var ended = Event(IncidentTraits.Violence, 0, phase: IncidentPhase.Ended, people: new[] { Injured });
            Assert.AreEqual(WitnessAction.None, Respond(Person(), ended).Action);
            foreach (bool withdraw in new[] { false, true })
            {
                var input = Inbox(Event(IncidentTraits.Hazard, 70, expires: 46));
                var mind = new WitnessResponse(1, Person(), Rules);
                var local = new ObservationFixture();
                mind.Advance(0, input, View, local);
                mind.Advance(40, input, View, local);
                if (withdraw)
                    input.Observe(Event(IncidentTraits.Hazard, 0, revision: 2, phase: IncidentPhase.Withdrawn,
                        tick: 43, people: new[] { Injured }), 43);
                var result = mind.Advance(withdraw ? 43 : 46, input, View, local);
                Assert.AreEqual(WitnessPhase.Recovering, result.Phase);
                Assert.AreEqual(IncidentEvidence.None, result.Evidence);
                Assert.AreEqual(0, result.Patient);
            }
        }

        [Test]
        public void OneHundredAndFiftySixObserversAreStaggeredAndDoNotDependOnListOrderOrPollingFrequency()
        {
            var delays = new HashSet<long>();
            var recoveries = new HashSet<long>();
            var input = Inbox(Event(IncidentTraits.Hazard, 85));
            var local = new ObservationFixture();
            var regular = new WitnessResponse[156];
            var sparse = new WitnessResponse[regular.Length];
            for (int i = 0; i < regular.Length; ++i)
            {
                regular[i] = new WitnessResponse(1, Person(i + 1), Rules);
                sparse[i] = new WitnessResponse(1, Person(i + 1), Rules);
                delays.Add(regular[i].Advance(0, input, View, local).NextReview);
            }
            for (int i = sparse.Length - 1; i >= 0; --i)
            {
                var notice = sparse[i].Advance(0, input, View, local);
                for (int t = 1; t <= 24; ++t)
                {
                    var result = regular[i].Advance(t, input, View, local);
                    Assert.AreEqual(t >= notice.NextReview ? WitnessAction.Flee : WitnessAction.None, result.Action);
                }
                var due = sparse[i].Advance(notice.NextReview, input, View, local);
                Assert.AreEqual(WitnessAction.Flee, due.Action);
                Assert.AreEqual(notice.NextReview, due.Since);
            }
            input.Observe(Event(IncidentTraits.Hazard, 0, revision: 2, tick: 25, phase: IncidentPhase.Withdrawn), 25);
            for (int i = 0; i < sparse.Length; ++i)
            {
                var a = regular[i].Advance(25, input, View, local);
                var b = sparse[i].Advance(25, input, View, local);
                Assert.AreEqual(a.Sequence, b.Sequence);
                Assert.AreEqual(a.NextReview, b.NextReview);
                recoveries.Add(a.NextReview);
            }
            Assert.GreaterOrEqual(delays.Count, 6);
            Assert.GreaterOrEqual(recoveries.Count, 40);
            Assert.IsFalse(delays.Contains(0));
            Assert.IsFalse(recoveries.Contains(25));
        }

        [TestCase(0)]
        [TestCase(100)]
        public void ClosedEvacuationNeverReplaysTheEscapeOrder(int residualThreat)
        {
            const IncidentTraits traits = IncidentTraits.Evacuate | IncidentTraits.Violence;
            var box = Inbox(Event(traits, 96));
            var mind = new WitnessResponse(1, Person(), Rules);
            var local = new ObservationFixture { Options = Street | WitnessOptions.EvacuationWarning };
            mind.Advance(0, box, View, local);
            Assert.AreEqual(WitnessAction.Evacuate, mind.Advance(25, box, View, local).Action);
            box.Observe(Event(traits, residualThreat, revision: 2, phase: IncidentPhase.Ended, tick: 26), 26);
            for (int tick = 26; tick < 100; tick++)
            {
                var intent = mind.Advance(tick, box, View, local);
                Assert.AreNotEqual(WitnessAction.Evacuate, intent.Action);
                Assert.AreNotEqual(WitnessAction.Flee, intent.Action);
                Assert.AreNotEqual(WitnessAction.Hide, intent.Action);
            }
        }

        [Test]
        public void OneCareSlotSelectsReachableOffersAndWaitsForRealCompletion()
        {
            var crisis = Event(IncidentTraits.Hazard, 10, people: new[] { Injured });
            var input = Inbox(crisis);
            var board = new IncidentAssignments(input, 1);
            WitnessOptions access = Street | WitnessOptions.AidReachable;
            var a = Respond(Person(11, WitnessRole.Medic, 90), crisis, access);
            var b = Respond(Person(14, WitnessRole.Medic, 90), crisis, access);
            var c = Respond(Person(19, WitnessRole.Medic, 90), crisis, access);
            var offers = new[] { new ReactionBid(a, 60, 93), new ReactionBid(c, 40, 81), new ReactionBid(b, 40, 81) };
            var patient = Injured.Id;
            Assert.AreEqual(SelectionStatus.NoCandidate, board.Select(40, 1, WitnessAction.Rescue, 999, 0, offers, out _));
            Assert.AreEqual(SelectionStatus.Proposed, board.Select(40, 1, WitnessAction.Rescue, patient, 0, offers, out var claim));
            Assert.AreEqual(14, claim.Intent.Witness);
            Array.Reverse(offers);
            Assert.AreEqual(SelectionStatus.Pending, board.Select(41, 1, WitnessAction.Rescue, patient, 0, offers, out var pending));
            Assert.AreEqual(claim.Sequence, pending.Sequence);
            Assert.AreEqual(SelectionStatus.Full, board.Select(42, 1, WitnessAction.Rescue, patient, 1, offers, out _));
            Assert.True(board.Resolve(claim, false));
            Assert.AreEqual(SelectionStatus.Proposed, board.Select(43, 1, WitnessAction.Rescue, patient, 0,
                new[] { new ReactionBid(a, 60, 93), new ReactionBid(c, 40, 81) }, out var retry));
            Assert.AreEqual(19, retry.Intent.Witness);
            Assert.False(board.Resolve(claim, true));
            Assert.True(board.Resolve(retry, true));
            Assert.False(board.Resolve(retry, true));
            Assert.AreEqual(SelectionStatus.Fulfilled, board.Select(44, 1, WitnessAction.Rescue, patient, 0, offers, out _));
            Assert.AreEqual(1, crisis.Wounded);
        }

        [Test]
        public void CompletedSlotsRetireOnlyWithTheWatermarkAndStaleBidsNeverReceiveASecondJob()
        {
            var scene = Event(IncidentTraits.Offence, 21);
            var input = Inbox(scene);
            var board = new IncidentAssignments(input, 2);
            var responder = Person(8, courage: 91, duty: 91);
            var first = Respond(responder, scene, Street | WitnessOptions.CanReport);
            var offers = new[] { new ReactionBid(first, 10, 60) };
            Assert.AreEqual(SelectionStatus.Proposed, board.Select(40, 1, WitnessAction.Report, 0, 0, offers, out var order));
            Assert.AreEqual(SelectionStatus.NoCandidate, board.Select(40, 1, WitnessAction.Report, 0, 1, offers, out _));
            Assert.True(board.Resolve(order, true));
            var update = Event(IncidentTraits.Offence, 22, revision: 2, phase: IncidentPhase.Changed, tick: 41);
            Assert.AreEqual(IncidentReceipt.Accepted, input.Observe(update, 41));
            Assert.AreEqual(SelectionStatus.NoCandidate, board.Select(41, 1, WitnessAction.Report, 0, 1, offers, out _));
            input.Observe(Event(IncidentTraits.Offence, 0, revision: 3, phase: IncidentPhase.Ended, tick: 42), 42);
            Assert.AreEqual(SelectionStatus.InvalidIncident, board.Select(42, 1, WitnessAction.Report, 0, 0, offers, out _));
            Assert.True(input.TryRetireThrough(1, 42));
            Assert.AreEqual(SelectionStatus.InvalidIncident, board.Select(43, 1, WitnessAction.Report, 0, 0, offers, out _));
            Assert.False(board.Resolve(order, false));
        }

        [Test]
        public void OneCheckpointPerTickPreservesEvidenceDelaysAndRecovery()
        {
            var profile = Person(23, courage: 80, duty: 90);
            var field = Inbox(Event(IncidentTraits.Offence, 58));
            var view = new ObservationFixture { Options = Street | WitnessOptions.CanReport };
            var live = new WitnessResponse(1, profile, Rules);
            var copy = WitnessResponse.Restore(field, profile, Rules, live.Capture());
            int requests = 0, resumes = 0;
            for (long tick = 0; tick <= 420; tick++)
            {
                if (tick == 48) field.Observe(Event(IncidentTraits.Offence, 0, revision: 2,
                    phase: IncidentPhase.Ended, tick: tick), tick);
                var a = live.Advance(tick, field, View, view);
                var b = copy.Advance(tick, field, View, view);
                Assert.AreEqual(a, b);
                copy = WitnessResponse.Restore(field, profile, Rules, copy.Capture());
                var again = copy.Advance(tick, field, View, view);
                Assert.False(again.Changed);
                Assert.AreEqual(a.Sequence, again.Sequence);
                if (b.Changed && b.RequestsAuthority) requests++;
                if (a.Action == WitnessAction.Replan)
                {
                    Assert.True(live.ConfirmReplan(a.Sequence));
                    Assert.True(copy.ConfirmReplan(b.Sequence));
                    resumes++;
                }
            }
            Assert.AreEqual(1, requests);
            Assert.AreEqual(1, resumes);
            Assert.AreEqual(WitnessPhase.Routine, copy.Capture().Phase);
        }

        [Test]
        public void WrongSessionPersonClockAndFabricatedEvidenceAreRejectedInIsolation()
        {
            var original = Person();
            var field = Inbox(Event(IncidentTraits.Offence, 42));
            var live = new WitnessResponse(1, original, Rules);
            var scene = new ObservationFixture();
            live.Advance(0, field, View, scene);
            var valid = live.Capture();
            Assert.Throws<ArgumentException>(() => WitnessResponse.Restore(new IncidentInbox(9, 5), original, Rules, valid));
            Assert.Throws<ArgumentException>(() => WitnessResponse.Restore(new IncidentInbox(1, 5), original, Rules, valid));
            Assert.Throws<ArgumentException>(() => WitnessResponse.Restore(field, Person(2), Rules, valid));
            Assert.Throws<ArgumentException>(() => WitnessResponse.Restore(field, original, new ReactionRules(30), valid));
            var bad = valid;
            bad.Evidence = IncidentEvidence.Identified;
            Assert.Throws<ArgumentException>(() => WitnessResponse.Restore(field, original, Rules, bad));
            bad = valid;
            bad.Action = WitnessAction.Intervene;
            Assert.Throws<ArgumentException>(() => WitnessResponse.Restore(field, original, Rules, bad));
            Assert.AreEqual(valid, live.Capture());
        }

        [Test]
        public void TwoCoordinatorsCannotAcknowledgeEachOthersAssignmentsEvenWithMatchingNumbers()
        {
            var accident = Event(IncidentTraits.Hazard, 15, people: new[] { Injured });
            var field = Inbox(accident);
            var left = new IncidentAssignments(field, 1);
            var right = new IncidentAssignments(field, 1);
            var bid = new ReactionBid(Respond(Person(role: WitnessRole.Medic, courage: 90), accident,
                Street | WitnessOptions.AidReachable), 6, 80);
            var offers = new[] { bid };
            Assert.AreEqual(SelectionStatus.Proposed, left.Select(40, 1, WitnessAction.Rescue, Injured.Id, 0, offers, out var a));
            Assert.AreEqual(SelectionStatus.Proposed, right.Select(40, 1, WitnessAction.Rescue, Injured.Id, 0, offers, out var b));
            Assert.AreEqual(a.Sequence, b.Sequence);
            Assert.False(right.Resolve(a, true));
            Assert.True(right.Resolve(b, false));
            Assert.True(left.Resolve(a, true));
        }
    }
}
