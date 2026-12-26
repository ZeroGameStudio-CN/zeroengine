using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Tests.Core
{
    public sealed class EncounterSchedulerAndTacticalChannelTests
    {
        private static CombatActorLifetime Actor(ulong id, uint gen = 1u) =>
            new CombatActorLifetime(new CombatActorId(id), gen);

        private static AttackIntent MakeIntent(
            ulong groupId,
            CombatActorLifetime actor,
            CombatActorLifetime target,
            string key = "melee",
            CombatRoleCategory role = CombatRoleCategory.Melee,
            int cost = 1,
            AttackIntentKind kind = AttackIntentKind.Ordinary,
            AttackWindowSpec? window = null,
            float priority = 0f,
            float posFit = 0.5f,
            float actorX = 0f,
            float targetX = 0f,
            CombatActorLifetime alternateTarget = default,
            bool tauntLocked = false,
            long linkedSignalId = 0L,
            bool useAnticipatedWindow = false)
        {
            return new AttackIntent
            {
                GroupId = groupId,
                Actor = actor,
                PrimaryTarget = target,
                AlternateTarget = alternateTarget,
                TargetLockedByTaunt = tauntLocked,
                IntentKey = key,
                Kind = kind,
                Role = role,
                BudgetCost = cost,
                TacticalPriority = priority,
                PositionFitScore = posFit,
                ActorPosition = new CombatVector3(actorX, 0f, 0f),
                TargetPosition = new CombatVector3(targetX, 0f, 0f),
                AlternateTargetPosition = new CombatVector3(targetX + 6f, 0f, 0f),
                Window = window ?? new AttackWindowSpec(0.30, 0.20, 0.35, 0.15),
                LinkedSignalId = linkedSignalId,
                UseAnticipatedWindow = useAnticipatedWindow
            };
        }

        [Test]
        public void EightMeleeActors_RotateFairlyWithoutMonopoly()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 1, maxTargetBudget: 1);
            policy.BreathingWindowSeconds = 0.0;
            policy.MinDangerOverlapGapSeconds = 0.05;
            scheduler.ConfigureGroup(1ul, policy);

            var target = Actor(100ul);
            var actors = new CombatActorLifetime[8];
            var grantCounts = new Dictionary<ulong, int>();
            for (int i = 0; i < 8; i++)
            {
                actors[i] = Actor((ulong)(i + 1));
                grantCounts[actors[i].ActorId.Value] = 0;
                scheduler.RegisterActor(1ul, actors[i], CombatRoleCategory.Melee, 0.0);
            }

            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();
            var intents = new AttackIntent[8];

            for (int round = 0; round < 16; round++)
            {
                double now = round * 1.2;
                for (int i = 0; i < 8; i++)
                    intents[i] = MakeIntent(1ul, actors[i], target, actorX: i - 4f, targetX: 0f);

                grants.Clear();
                waits.Clear();
                scheduler.EvaluateBatch(now, intents, grants, waits);

                Assert.That(grants.Count, Is.EqualTo(1), $"Round {round} should grant exactly 1 attacker.");
                Assert.That(waits.Count, Is.EqualTo(7), $"Round {round} should issue wait directives to 7 peers.");
                grantCounts[grants[0].Actor.ActorId.Value]++;
                scheduler.CompleteGrant(grants[0].GrantId, now + 0.9);
            }

            foreach (var pair in grantCounts)
            {
                Assert.That(pair.Value, Is.EqualTo(2), $"Actor {pair.Key} should receive exactly 2 turns in 16 rounds.");
            }
        }

        [Test]
        public void HighCostBudgetReservoir_PreventsSmallAttacksFromStarvingExpensiveAttack()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 2);
            policy.BreathingWindowSeconds = 0.0;
            policy.MinDangerOverlapGapSeconds = 0.0;
            policy.MaxMeleePerTarget = 2;
            policy.HighCostThreshold = 2;
            policy.HighCostReserveMaxWaitSeconds = 1.5;
            scheduler.ConfigureGroup(1ul, policy);

            var smallA = Actor(1ul);
            var smallB = Actor(2ul);
            var heavy = Actor(3ul);
            var target = Actor(100ul);
            scheduler.RegisterActor(1ul, smallA, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, smallB, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, heavy, CombatRoleCategory.Boss, 0.0);

            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();

            // Round 0 (t=0.0): smallA claims 1 unit (duration 1.0s), leaving 1 unit so heavy (cost 2) waits.
            scheduler.EvaluateBatch(0.0, new[]
            {
                MakeIntent(1ul, smallA, target, "lightA", cost: 1, priority: 5f, window: new AttackWindowSpec(0.2, 0.2, 0.6)),
                MakeIntent(1ul, heavy, target, "heavy", CombatRoleCategory.Boss, cost: 2, priority: 1f, window: new AttackWindowSpec(0.3, 0.2, 0.5))
            }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(1));
            Assert.That(grants[0].Actor, Is.EqualTo(smallA));

            // Keep 1 unit occupied at t=1.6 while heavy has waited 1.6s (> HighCostReserveMaxWaitSeconds=1.5).
            // smallB wants 1 unit with higher priority, but must yield via HighCostBudgetReservoir so heavy can accumulate 2 units!
            grants.Clear();
            waits.Clear();
            scheduler.EvaluateBatch(1.6, new[]
            {
                MakeIntent(1ul, smallB, target, "lightB", cost: 1, priority: 10f, window: new AttackWindowSpec(0.2, 0.2, 0.6)),
                MakeIntent(1ul, heavy, target, "heavy", CombatRoleCategory.Boss, cost: 2, priority: 1f, window: new AttackWindowSpec(0.3, 0.2, 0.5))
            }, grants, waits);

            Assert.That(grants.Count, Is.EqualTo(1));
            Assert.That(grants[0].Actor, Is.EqualTo(heavy), "Heavy attack must be granted once budget is free and reservoir protected it.");
            Assert.That(waits.Count, Is.EqualTo(1));
            Assert.That(waits[0].Reason, Is.EqualTo(EncounterDenyReason.HighCostBudgetReservoir));
        }

        [Test]
        public void FourStageTimingWindow_AllowsWindupDuringRecovery_BlocksOverlappingActiveDanger()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 2);
            policy.MaxMeleePerTarget = 2;
            policy.MinDangerOverlapGapSeconds = 0.25;
            policy.BreathingWindowSeconds = 0.0;
            policy.AllowOverlapWithRecovery = true;
            scheduler.ConfigureGroup(1ul, policy);

            var bossA = Actor(1ul);
            var bossB = Actor(2ul);
            var target = Actor(100ul);
            scheduler.RegisterActor(1ul, bossA, CombatRoleCategory.Boss, 0.0);
            scheduler.RegisterActor(1ul, bossB, CombatRoleCategory.Boss, 0.0);

            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();

            // Boss A at t=0.0: windup 0.20, active [0.20, 0.50], recovery [0.50, 1.30]
            var winA = new AttackWindowSpec(0.20, 0.30, 0.80);
            scheduler.EvaluateBatch(0.0, new[] { MakeIntent(1ul, bossA, target, "bossA", CombatRoleCategory.Boss, window: winA) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(1));

            // Attempt Boss B at t=0.10 with windup 0.30 -> active [0.40, 0.65] overlaps Boss A active [0.20, 0.50] + gap 0.25 -> DENIED!
            grants.Clear();
            waits.Clear();
            var winBShort = new AttackWindowSpec(0.30, 0.25, 0.40);
            scheduler.EvaluateBatch(0.10, new[] { MakeIntent(1ul, bossB, target, "bossB_early", CombatRoleCategory.Boss, window: winBShort) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(0));
            Assert.That(waits[0].Reason, Is.EqualTo(EncounterDenyReason.DangerWindowOverlap));

            // Attempt Boss B at t=0.55 (during Boss A's recovery!) with windup 0.30 -> active [0.85, 1.10] >= 0.50 + 0.25 -> GRANTED!
            grants.Clear();
            waits.Clear();
            scheduler.EvaluateBatch(0.55, new[] { MakeIntent(1ul, bossB, target, "bossB_staggered", CombatRoleCategory.Boss, window: winBShort) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(1), "Boss B should wind up cleanly during Boss A recovery when active danger stays separated.");
        }

        [Test]
        public void BreathingWindow_EnforcedEvenUnderStarvationBoost()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 2);
            policy.MaxMeleePerTarget = 2;
            policy.MinDangerOverlapGapSeconds = 0.0;
            policy.BurstPressureThreshold = 2;
            policy.BurstWindowSeconds = 5.0;
            policy.BreathingWindowSeconds = 1.0;
            policy.StarvationTimeoutSeconds = 0.5;
            scheduler.ConfigureGroup(1ul, policy);

            var a = Actor(1ul);
            var b = Actor(2ul);
            var starved = Actor(3ul);
            var target = Actor(100ul);
            scheduler.RegisterActor(1ul, a, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, b, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, starved, CombatRoleCategory.Melee, 0.0);

            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();
            var fastWin = new AttackWindowSpec(0.05, 0.15, 0.05);

            // Grant 1 at t=1.0, Grant 2 at t=1.3 -> activeEnd=1.5 -> breathing until 2.5!
            scheduler.EvaluateBatch(1.0, new[] { MakeIntent(1ul, a, target, window: fastWin) }, grants, waits);
            scheduler.CompleteGrant(grants[0].GrantId, 1.25);
            grants.Clear(); waits.Clear();

            scheduler.EvaluateBatch(1.3, new[] { MakeIntent(1ul, b, target, window: fastWin) }, grants, waits);
            scheduler.CompleteGrant(grants[0].GrantId, 1.55);
            grants.Clear(); waits.Clear();

            // At t=1.8, starved has waited 1.8s (> StarvationTimeoutSeconds=0.5), yet breathing window is active until 2.5!
            scheduler.EvaluateBatch(1.8, new[] { MakeIntent(1ul, starved, target, window: fastWin) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(0), "Safety breathing window must outrank anti-starvation.");
            Assert.That(waits[0].Reason, Is.EqualTo(EncounterDenyReason.BreathingWindowActive));
            Assert.That(waits[0].Kind, Is.EqualTo(WaitDirectiveKind.BackOffBreathing));

            // At t=2.6 (after breathing ends), starved is immediately granted with StarvationBoostApplied!
            grants.Clear(); waits.Clear();
            scheduler.EvaluateBatch(2.6, new[] { MakeIntent(1ul, starved, target, window: fastWin) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(1));
            Assert.That(grants[0].StarvationBoostApplied, Is.True);
        }

        [Test]
        public void MultiPlayerTargeting_BalancesPressureUnlessLockedByTaunt()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 3, maxTargetBudget: 1);
            policy.BreathingWindowSeconds = 0.0;
            scheduler.ConfigureGroup(1ul, policy);

            var mob1 = Actor(1ul);
            var mob2 = Actor(2ul);
            var mob3 = Actor(3ul);
            var p1 = Actor(101ul);
            var p2 = Actor(102ul);
            scheduler.RegisterActor(1ul, mob1, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, mob2, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, mob3, CombatRoleCategory.Melee, 0.0);

            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();

            // mob1 takes p1 (fills p1's target budget=1).
            scheduler.EvaluateBatch(0.0, new[]
            {
                MakeIntent(1ul, mob1, p1, alternateTarget: p2, tauntLocked: false)
            }, grants, waits);
            Assert.That(grants[0].AssignedTarget, Is.EqualTo(p1));

            // mob2 is NOT taunt-locked -> redirects to less pressured p2!
            // mob3 IS taunt-locked to p1 -> MUST NOT redirect to p2 (deferred on p1 instead)!
            grants.Clear(); waits.Clear();
            scheduler.EvaluateBatch(0.1, new[]
            {
                MakeIntent(1ul, mob2, p1, alternateTarget: p2, tauntLocked: false),
                MakeIntent(1ul, mob3, p1, alternateTarget: p2, tauntLocked: true)
            }, grants, waits);

            Assert.That(grants.Count, Is.EqualTo(1));
            Assert.That(grants[0].Actor, Is.EqualTo(mob2));
            Assert.That(grants[0].AssignedTarget, Is.EqualTo(p2));
            Assert.That(waits.Count, Is.EqualTo(1));
            Assert.That(waits[0].Actor, Is.EqualTo(mob3));
            Assert.That(waits[0].Target, Is.EqualTo(p1), "Taunt-locked attacker must stay on taunting target.");
        }

        [Test]
        public void HazardLease_PersistsAfterCasterStateExit_AndDeduplicatesByEffectId()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 1);
            policy.BreathingWindowSeconds = 0.0;
            policy.MinDangerOverlapGapSeconds = 0.2;
            scheduler.ConfigureGroup(1ul, policy);

            var raguel = Actor(3ul);
            var sariel = Actor(1ul);
            var player = Actor(100ul);

            // Raguel drops 4 pillars (detached hazard) active [1.0, 4.0] and immediately exits its casting state.
            long lease1 = scheduler.HazardLeases.Register(new HazardLeaseRequest
            {
                GroupId = 1ul,
                Owner = raguel,
                Target = CombatActorLifetime.None, // arena-wide hazard
                CastId = 42,
                EffectInstanceId = 7,
                HazardTag = "raguel.pillars",
                Role = CombatRoleCategory.AreaHazard,
                PressureUnits = 1,
                ActiveStartAt = 1.0,
                ActiveEndAt = 4.0
            }, now: 1.0);

            // Re-registering same (Owner, CastId, EffectInstanceId) updates in place without double-charging.
            long leaseDup = scheduler.HazardLeases.Register(new HazardLeaseRequest
            {
                GroupId = 1ul,
                Owner = raguel,
                Target = CombatActorLifetime.None,
                CastId = 42,
                EffectInstanceId = 7,
                HazardTag = "raguel.pillars",
                Role = CombatRoleCategory.AreaHazard,
                PressureUnits = 1,
                ActiveStartAt = 1.0,
                ActiveEndAt = 4.5
            }, now: 1.1);

            Assert.That(leaseDup, Is.EqualTo(lease1));
            Assert.That(scheduler.HazardLeases.TotalActiveCount, Is.EqualTo(1));

            // Even though Raguel has no active state grant, Sariel cannot ignore the lingering arena hazard pressure!
            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();
            scheduler.EvaluateBatch(2.0, new[] { MakeIntent(1ul, sariel, player) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(0));
            Assert.That(waits[0].Reason, Is.EqualTo(EncounterDenyReason.TargetBudgetFull));

            // After hazard expires at 4.5, pressure frees automatically.
            grants.Clear(); waits.Clear();
            scheduler.EvaluateBatch(4.6, new[] { MakeIntent(1ul, sariel, player) }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(1));
            Assert.That(scheduler.HazardLeases.TotalActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void TacticalChannel_FullLifecycle_Dedup_HopGuard_StunExpiry_AndSharedBudget()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 2);
            policy.MaxMeleePerTarget = 2;
            policy.BreathingWindowSeconds = 0.0;
            policy.MinDangerOverlapGapSeconds = 0.1;
            scheduler.ConfigureGroup(1ul, policy);

            var channel = new TacticalChannel();
            var angel01 = Actor(1ul, gen: 1u);
            var angel03 = Actor(3ul, gen: 1u);
            var angel04 = Actor(4ul, gen: 1u);
            var player = Actor(100ul, gen: 1u);

            // Publish signal on Angel01's core skill castId=55 with anticipated window for 1 partner.
            var pubResult = channel.Publish(new TacticalSignalRequest
            {
                GroupId = 1ul,
                SignalKey = "angel01.claw.hit",
                Publisher = angel01,
                CastId = 55,
                Target = TacticalTargetPayload.ForEnemy(player, new CombatVector3(2f, 0f, 0f)),
                TtlSeconds = 1.5,
                MaxClaims = 1,
                HopDepth = 0,
                MaxHopDepth = 1,
                Priority = 10f,
                AnticipatedBudgetUnits = 1,
                AnticipatedWindowSeconds = 1.2
            }, now: 1.0, out long sigId, scheduler);

            Assert.That(pubResult, Is.EqualTo(TacticalPublishResult.Published));
            Assert.That(sigId, Is.GreaterThan(0));

            // Per-cast dedup rejects repeated emission of same (Publisher, CastId, SignalKey).
            var dupResult = channel.Publish(new TacticalSignalRequest
            {
                GroupId = 1ul,
                SignalKey = "angel01.claw.hit",
                Publisher = angel01,
                CastId = 55,
                Target = TacticalTargetPayload.ForEnemy(player),
                TtlSeconds = 1.5
            }, now: 1.1, out _, scheduler);
            Assert.That(dupResult, Is.EqualTo(TacticalPublishResult.DuplicateCastSignal));

            // Hop guard rejects HopDepth > MaxHopDepth (default 1) to prevent infinite A->B->A chains.
            var hopResult = channel.Publish(new TacticalSignalRequest
            {
                GroupId = 1ul,
                SignalKey = "angel03.chain.overflow",
                Publisher = angel03,
                CastId = 99,
                Target = TacticalTargetPayload.ForEnemy(player),
                TtlSeconds = 1.0,
                HopDepth = 2,
                MaxHopDepth = 1
            }, now: 1.2, out _, scheduler);
            Assert.That(hopResult, Is.EqualTo(TacticalPublishResult.HopLimitExceeded));

            // Angel03 queries and claims, then gets stunned -> ReleaseClaim frees it -> Angel04 claims & commits.
            var matches = new List<TacticalSignalSnapshot>();
            Assert.That(channel.QueryMatching(1ul, angel03, "angel01.claw.hit", 1.2, matches, scheduler: scheduler), Is.EqualTo(1));
            Assert.That(channel.TryClaim(sigId, angel03, 1.2, out var claimedSnap, scheduler: scheduler), Is.True);
            Assert.That(claimedSnap.State, Is.EqualTo(TacticalSignalState.Claimed));
            Assert.That(claimedSnap.AnticipatedWindowId, Is.GreaterThan(0));

            // Angel03 stunned before commit -> releases claim.
            Assert.That(channel.ReleaseClaimsForActor(angel03, 1.3, scheduler), Is.EqualTo(1));

            // Angel04 claims and schedules via single EncounterScheduler consuming the anticipated window!
            Assert.That(channel.TryClaim(sigId, angel04, 1.35, out _, scheduler: scheduler), Is.True);
            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();
            scheduler.EvaluateBatch(1.35, new[]
            {
                MakeIntent(1ul, angel04, player, "angel04.followup", CombatRoleCategory.Boss,
                    cost: 1, kind: AttackIntentKind.TacticalReaction, linkedSignalId: sigId, useAnticipatedWindow: true)
            }, grants, waits);
            Assert.That(grants.Count, Is.EqualTo(1));
            Assert.That(grants[0].LinkedSignalId, Is.EqualTo(sigId));
            Assert.That(channel.TryCommit(sigId, angel04, 1.35, scheduler), Is.True);

            // Stunned-past-TTL test: publish an Ally/Revival signal, claim it, let TTL expire -> TryCommit MUST fail!
            var allyPub = channel.Publish(new TacticalSignalRequest
            {
                GroupId = 1ul,
                SignalKey = "ally.downed",
                Publisher = angel01,
                CastId = 77,
                Target = TacticalTargetPayload.ForRevival(angel01),
                TtlSeconds = 0.5,
                MaxClaims = 1
            }, now: 5.0, out long revSigId);
            Assert.That(allyPub, Is.EqualTo(TacticalPublishResult.Published));
            Assert.That(channel.TryClaim(revSigId, angel03, 5.1, out var revSnap), Is.True);
            Assert.That(revSnap.Target.Kind, Is.EqualTo(TacticalTargetKind.RevivalCandidate));
            Assert.That(channel.TryCommit(revSigId, angel03, 5.6), Is.False, "Expired signal must never commit late.");
        }

        [Test]
        public void DeterministicReplay_AndShadowMode_ProduceExactReproducibleTraces()
        {
            var runA = RunReplayScript(EncounterRolloutMode.Enforced);
            var runB = RunReplayScript(EncounterRolloutMode.Enforced);
            Assert.That(runA.Count, Is.EqualTo(runB.Count));
            Assert.That(runA.Count, Is.GreaterThan(0));
            for (int i = 0; i < runA.Count; i++)
            {
                Assert.That(runA[i].Actor, Is.EqualTo(runB[i].Actor));
                Assert.That(runA[i].Granted, Is.EqualTo(runB[i].Granted));
                Assert.That(runA[i].DenyReason, Is.EqualTo(runB[i].DenyReason));
                Assert.That(runA[i].WaitKind, Is.EqualTo(runB[i].WaitKind));
                Assert.That(runA[i].Score, Is.EqualTo(runB[i].Score).Within(1e-5f));
            }

            // Shadow mode never holds live active grants while still recording shadow trace decisions.
            var shadow = new EncounterScheduler(EncounterRolloutMode.Shadow);
            shadow.ConfigureGroup(1ul, EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 1, maxTargetBudget: 1));
            var target = Actor(100ul);
            var a = Actor(1ul);
            var b = Actor(2ul);
            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();
            shadow.EvaluateBatch(0.0, new[] { MakeIntent(1ul, a, target), MakeIntent(1ul, b, target) }, grants, waits);
            Assert.That(shadow.ActiveGrantCount, Is.EqualTo(0), "Shadow mode must not mutate live budget occupancy.");
            Assert.That(shadow.Trace.Count, Is.EqualTo(2));
            Assert.That(shadow.Trace[0].ShadowOnly, Is.True);
        }

        [Test]
        public void PerGroupRolloutMode_IsolatesShadowAndEnforcedGroupsInSameBatch()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            scheduler.ConfigureGroup(1ul, EncounterSchedulerPolicy.CreateDefault(1, 1), EncounterRolloutMode.Shadow);
            scheduler.ConfigureGroup(2ul, EncounterSchedulerPolicy.CreateDefault(1, 1), EncounterRolloutMode.Enforced);

            var p = Actor(100ul);
            var s1 = Actor(1ul); var s2 = Actor(2ul);
            var e1 = Actor(3ul); var e2 = Actor(4ul);
            var grants = new List<AttackGrant>(); var waits = new List<WaitDirective>();
            scheduler.EvaluateBatch(0.0, new[]
            {
                MakeIntent(1ul, s1, p), MakeIntent(1ul, s2, p),
                MakeIntent(2ul, e1, p), MakeIntent(2ul, e2, p)
            }, grants, waits);

            Assert.That(scheduler.ActiveGrantCount, Is.EqualTo(1), "Only Enforced group should hold a live grant.");
            Assert.That(grants.FindAll(g => g.GroupId == 1ul && g.IsShadowOnly).Count, Is.EqualTo(2));
            Assert.That(grants.FindAll(g => g.GroupId == 2ul && !g.IsShadowOnly).Count, Is.EqualTo(1));
            Assert.That(waits.FindAll(w => w.Actor.Matches(e2)).Count, Is.EqualTo(1));
        }

        [Test]
        public void SameFrameBatch_SplitsUntauntedActorsAcrossAlternateTarget_AndAtomicReplacePreservesOldGrantOnDeny()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 1);
            policy.BreathingWindowSeconds = 0.0;
            scheduler.ConfigureGroup(1ul, policy);

            var m1 = Actor(1ul); var m2 = Actor(2ul); var m3 = Actor(3ul);
            var p1 = Actor(101ul); var p2 = Actor(102ul);
            var grants = new List<AttackGrant>(); var waits = new List<WaitDirective>();

            // Same-frame batch: m1 takes p1, m2 dynamically falls back to p2, m3 (taunt-locked on p1) waits!
            scheduler.EvaluateBatch(0.0, new[]
            {
                MakeIntent(1ul, m1, p1, alternateTarget: p2, tauntLocked: false, priority: 5f),
                MakeIntent(1ul, m2, p1, alternateTarget: p2, tauntLocked: false, priority: 3f),
                MakeIntent(1ul, m3, p1, alternateTarget: p2, tauntLocked: true, priority: 1f)
            }, grants, waits);

            Assert.That(grants.Count, Is.EqualTo(2));
            Assert.That(grants[0].AssignedTarget, Is.EqualTo(p1));
            Assert.That(grants[1].AssignedTarget, Is.EqualTo(p2));
            Assert.That(waits.Count, Is.EqualTo(1));
            Assert.That(waits[0].Actor, Is.EqualTo(m3));

            // Atomic grant replacement: m1 asks for cost=2 (exceeds remaining group budget 1 -> denied) -> old grant MUST survive; cost=1 -> atomically replaced!
            var replaceFail = MakeIntent(1ul, m1, p1, "heavy", cost: 2);
            replaceFail.ReplacingGrantId = grants[0].GrantId;
            Assert.That(scheduler.TryEvaluateSingle(0.1, in replaceFail, out _, out var denyWait), Is.False);
            Assert.That(denyWait.Reason, Is.EqualTo(EncounterDenyReason.GroupBudgetFull));
            Assert.That(scheduler.HasActiveGrant(m1), Is.True, "Failed replacement must preserve existing grant.");

            var replaceOk = MakeIntent(1ul, m1, p1, "combo2", cost: 1);
            replaceOk.ReplacingGrantId = grants[0].GrantId;
            Assert.That(scheduler.TryEvaluateSingle(0.1, in replaceOk, out var nextGrant, out _), Is.True);
            Assert.That(nextGrant.GrantId, Is.Not.EqualTo(grants[0].GrantId));
            Assert.That(scheduler.ActiveGrantCount, Is.EqualTo(2));
        }

        [Test]
        public void HazardSkipDangerOverlap_AndCancelIfUnconsumed_HonorContracts()
        {
            var scheduler = new EncounterScheduler(EncounterRolloutMode.Enforced);
            var policy = EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 3, maxTargetBudget: 2);
            policy.BreathingWindowSeconds = 0.0;
            scheduler.ConfigureGroup(1ul, policy);
            var bossA = Actor(1ul); var bossB = Actor(2ul); var player = Actor(100ul);

            scheduler.HazardLeases.Register(new HazardLeaseRequest
            {
                GroupId = 1ul, Owner = bossA, Target = CombatActorLifetime.None, CastId = 1, EffectInstanceId = 1,
                Role = CombatRoleCategory.AreaHazard, PressureUnits = 1, ActiveStartAt = 0.0, ActiveEndAt = 5.0, SkipDangerOverlap = true
            }, now: 0.0);
            Assert.That(scheduler.TryEvaluateSingle(0.5, MakeIntent(1ul, bossB, player, role: CombatRoleCategory.Boss), out _, out _), Is.True,
                "SkipDangerOverlap hazard charges 1 pressure unit without hard-blocking when MaxTargetBudget=2.");

            var channel = new TacticalChannel();
            channel.Publish(new TacticalSignalRequest { GroupId = 1ul, SignalKey = "sig.a", Publisher = bossA, CastId = 1, Target = TacticalTargetPayload.ForEnemy(player), TtlSeconds = 2.0 }, 0.0, out long s1);
            Assert.That(channel.TryClaim(s1, bossB, 0.1, out _), Is.True);
            Assert.That(channel.CancelIfUnconsumed(s1), Is.False, "Already claimed signal must not be cancelled by CancelIfUnconsumed.");
            channel.Publish(new TacticalSignalRequest { GroupId = 1ul, SignalKey = "sig.b", Publisher = bossA, CastId = 2, Target = TacticalTargetPayload.ForEnemy(player), TtlSeconds = 2.0 }, 0.2, out long s2);
            Assert.That(channel.CancelIfUnconsumed(s2), Is.True, "Unclaimed signal must cancel cleanly.");
        }

        private static List<EncounterDecisionTraceEntry> RunReplayScript(EncounterRolloutMode mode)
        {
            var scheduler = new EncounterScheduler(mode);
            scheduler.ConfigureGroup(1ul, EncounterSchedulerPolicy.CreateDefault(maxGroupBudget: 2, maxTargetBudget: 1));
            var a = Actor(1ul);
            var b = Actor(2ul);
            var c = Actor(3ul);
            var t = Actor(100ul);
            scheduler.RegisterActor(1ul, a, CombatRoleCategory.Melee, 0.0);
            scheduler.RegisterActor(1ul, b, CombatRoleCategory.Ranged, 0.0);
            scheduler.RegisterActor(1ul, c, CombatRoleCategory.Boss, 0.0);

            var grants = new List<AttackGrant>();
            var waits = new List<WaitDirective>();
            for (int step = 0; step < 5; step++)
            {
                double now = step * 0.5;
                grants.Clear(); waits.Clear();
                scheduler.EvaluateBatch(now, new[]
                {
                    MakeIntent(1ul, a, t, "a", CombatRoleCategory.Melee, actorX: -2f, targetX: 0f),
                    MakeIntent(1ul, b, t, "b", CombatRoleCategory.Ranged, actorX: 5f, targetX: 0f),
                    MakeIntent(1ul, c, t, "c", CombatRoleCategory.Boss, actorX: 2f, targetX: 0f)
                }, grants, waits);
            }
            return new List<EncounterDecisionTraceEntry>(scheduler.Trace);
        }
    }
}
