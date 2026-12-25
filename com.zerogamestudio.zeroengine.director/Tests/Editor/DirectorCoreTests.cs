using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Director;

namespace ZeroEngine.Director.Tests
{
    public class DirectorCoreTests
    {
        [Test]
        public void ThreeRoomScenario_GuaranteedSupportYieldsWithoutResettingMisses_ThenApprovesAndEnforcesRollingWindow()
        {
            var profile = DirectorProfile.CreateBoundedGrowthExperiment(
                "study.three-rooms", maxWeightBps: 12500, minimumEligibleMisses: 2, rollingWindowCombatRooms: 3, "IsolatedStudy");
            var session = new DirectorSession(profile, runId: "run-001");
            session.RegisterProposer(new WithinTierAffinityProposer());

            // Pre-condition: player chose bleed (35/50) and already missed 2 eligible initial offers.
            session.State.SetConsecutiveMisses("Bleed", 2);

            // Room 7: StatForge already presented guaranteed support in this room -> card offer must yield with AlreadySupported.
            session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-room7-forge",
                OpportunityKey = "forge:room7",
                Domain = "stat_forge",
                Channel = "growth",
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 7,
                RoomEpoch = 700,
                GuaranteedSupportShown = true,
                Summary = "StatForge pity guaranteed slot displayed."
            });

            var snapRoom7 = CreateGrowthSnapshot("run-001", "IsolatedStudy", combatRooms: 7, roomId: "Room_7", roomEpoch: 700,
                targetKey: "Bleed", progress: 35, threshold: 50, guaranteedShownInRoom: true);
            var oppRoom7 = CreateGrowthOpportunity("card:room7:0", new[] { "Bleed_21", "Fire_3", "Cold_5" }, new[] { "Bleed_21" });
            var plan7 = session.EvaluateOpportunity(snapRoom7, oppRoom7);

            Assert.That(plan7.DecisionKind, Is.EqualTo(DirectorDecisionKind.Unchanged));
            Assert.That(plan7.ReasonCode, Is.EqualTo(DirectorRejectionCode.AlreadySupported));
            Assert.That(plan7.ShouldModifyDomain, Is.False);
            Assert.That(session.State.TotalGlobalSpends, Is.EqualTo(0));

            // Room 7 card offer still had no Bleed shown -> miss streak keeps counting (now 3), NOT reset by StatForge!
            session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-room7-card",
                OpportunityKey = "card:room7:0",
                Domain = "cards",
                Channel = "growth",
                TargetKey = "Bleed",
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 7,
                RoomEpoch = 700,
                WasEligibleInitialFreeOffer = true,
                HadReachableTargetCandidate = true,
                TargetWasShown = false,
                Summary = "No bleed card shown."
            });
            Assert.That(session.State.GetConsecutiveMisses("Bleed"), Is.EqualTo(3));

            // Room 8: No strong support -> director approves within-tier 1.25x affinity, reserves, displays & spends rolling window.
            var snapRoom8 = CreateGrowthSnapshot("run-001", "IsolatedStudy", combatRooms: 8, roomId: "Room_8", roomEpoch: 800,
                targetKey: "Bleed", progress: 35, threshold: 50, guaranteedShownInRoom: false);
            var oppRoom8 = CreateGrowthOpportunity("card:room8:0", new[] { "Bleed_21", "Poison_2", "Normal_4" }, new[] { "Bleed_21" });
            var plan8 = session.EvaluateOpportunity(snapRoom8, oppRoom8);

            Assert.That(plan8.DecisionKind, Is.EqualTo(DirectorDecisionKind.ApprovedAction));
            Assert.That(plan8.ShouldModifyDomain, Is.True);
            Assert.That(plan8.EffectiveWeightBasisPoints, Is.EqualTo(12500));
            Assert.That(DirectorWeightHelper.GetCandidateMultiplier(plan8, "Bleed_21"), Is.EqualTo(1.25d).Within(1e-9));
            Assert.That(DirectorWeightHelper.GetCandidateMultiplier(plan8, "Poison_2"), Is.EqualTo(1.0d).Within(1e-9));

            Assert.That(session.TryReserve(plan8, session.State.StateRevision, 0, 8, out var res8, out _), Is.True);
            Assert.That(session.State.ActiveReservationCount, Is.EqualTo(1));

            // Even if player sees Bleed_21 and declines it, exposure spends quota and resets miss streak!
            Assert.That(session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-room8-display",
                OpportunityKey = "card:room8:0",
                ReservationId = res8.ReservationId,
                Domain = "cards",
                Channel = "growth",
                TargetKey = "Bleed",
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 8,
                RoomEpoch = 800,
                WasEligibleInitialFreeOffer = true,
                HadReachableTargetCandidate = true,
                TargetWasShown = true,
                TargetWasPicked = false,
                Summary = "Bleed_21 shown to player."
            }), Is.True);
            Assert.That(session.State.TotalGlobalSpends, Is.EqualTo(1));
            Assert.That(session.State.ActiveReservationCount, Is.EqualTo(0));
            Assert.That(session.State.GetConsecutiveMisses("Bleed"), Is.EqualTo(0));

            // Room 9 & Room 10 (within 3-combat-room window [8, 9, 10]): even if misses build up, quota blocks second help.
            session.State.SetConsecutiveMisses("Bleed", 2);
            var snapRoom9 = CreateGrowthSnapshot("run-001", "IsolatedStudy", combatRooms: 9, roomId: "Room_9", roomEpoch: 900,
                targetKey: "Bleed", progress: 35, threshold: 50, guaranteedShownInRoom: false);
            var plan9 = session.EvaluateOpportunity(snapRoom9, CreateGrowthOpportunity("card:room9:0", new[] { "Bleed_21" }, new[] { "Bleed_21" }));
            Assert.That(plan9.DecisionKind, Is.EqualTo(DirectorDecisionKind.Unchanged));
            Assert.That(plan9.ReasonCode, Is.EqualTo(DirectorRejectionCode.QuotaExhausted));

            // Room 11 (11 - 8 = 3 >= RollingWindow 3 and > Cooldown 2): quota reopens!
            var snapRoom11 = CreateGrowthSnapshot("run-001", "IsolatedStudy", combatRooms: 11, roomId: "Room_11", roomEpoch: 1100,
                targetKey: "Bleed", progress: 35, threshold: 50, guaranteedShownInRoom: false);
            var plan11 = session.EvaluateOpportunity(snapRoom11, CreateGrowthOpportunity("card:room11:0", new[] { "Bleed_21" }, new[] { "Bleed_21" }));
            Assert.That(plan11.DecisionKind, Is.EqualTo(DirectorDecisionKind.ApprovedAction));
        }

        [Test]
        public void HardConstraints_FailClosedForDisabledShadowLeaderboardMultiplayerPaidRerollAndFrozen()
        {
            var opp = CreateGrowthOpportunity("card:r5:0", new[] { "Bleed_21" }, new[] { "Bleed_21" });
            var snap = CreateGrowthSnapshot("run-2", "IsolatedStudy", 5, "Room_5", 500, "Bleed", 35, 50, false);
            snap.TargetEligibleMissesOverride = 3;

            // Disabled
            var disabledSession = new DirectorSession(DirectorProfile.CreateDefaultDisabled());
            disabledSession.RegisterProposer(new WithinTierAffinityProposer());
            var pDisabled = disabledSession.EvaluateOpportunity(snap, opp);
            Assert.That(pDisabled.ReasonCode, Is.EqualTo(DirectorRejectionCode.Disabled));
            Assert.That(pDisabled.ShouldModifyDomain, Is.False);

            // ShadowOnly records approval intent without modifying domain or allowing reservation
            var shadowSession = new DirectorSession(DirectorProfile.CreateDefaultShadow());
            shadowSession.RegisterProposer(new WithinTierAffinityProposer());
            var pShadow = shadowSession.EvaluateOpportunity(snap, opp);
            Assert.That(pShadow.DecisionKind, Is.EqualTo(DirectorDecisionKind.ApprovedAction));
            Assert.That(pShadow.IsShadowOnly, Is.True);
            Assert.That(pShadow.ShouldModifyDomain, Is.False);
            Assert.That(DirectorWeightHelper.GetCandidateMultiplier(pShadow, "Bleed_21"), Is.EqualTo(1.0d));
            Assert.That(shadowSession.TryReserve(pShadow, shadowSession.State.StateRevision, 0, 5, out _, out string rej), Is.False);
            Assert.That(rej, Is.EqualTo(DirectorRejectionCode.ShadowModeNoReservation));

            // ExecuteBounded forbids leaderboard / multiplayer / legacy save / non-whitelisted mode / paid reroll / frozen
            var execProfile = DirectorProfile.CreateBoundedGrowthExperiment("exec", 12500, 2, 3, "IsolatedStudy");
            var execSession = new DirectorSession(execProfile);
            execSession.RegisterProposer(new WithinTierAffinityProposer());

            snap.IsLeaderboardEligible = true;
            Assert.That(execSession.EvaluateOpportunity(snap, CreateGrowthOpportunity("op:lb", new[] { "Bleed_21" }, new[] { "Bleed_21" })).ReasonCode,
                Is.EqualTo(DirectorRejectionCode.RestrictedRunContext));
            snap.IsLeaderboardEligible = false;

            snap.IsMultiplayer = true;
            Assert.That(execSession.EvaluateOpportunity(snap, CreateGrowthOpportunity("op:mp", new[] { "Bleed_21" }, new[] { "Bleed_21" })).ReasonCode,
                Is.EqualTo(DirectorRejectionCode.RestrictedRunContext));
            snap.IsMultiplayer = false;

            snap.ModeId = "Basic";
            Assert.That(execSession.EvaluateOpportunity(snap, CreateGrowthOpportunity("op:basic", new[] { "Bleed_21" }, new[] { "Bleed_21" })).ReasonCode,
                Is.EqualTo(DirectorRejectionCode.ModeForbidden));
            snap.ModeId = "IsolatedStudy";

            var rerollOpp = CreateGrowthOpportunity("op:reroll", new[] { "Bleed_21" }, new[] { "Bleed_21" });
            rerollOpp.IsPaidOrReroll = true;
            Assert.That(execSession.EvaluateOpportunity(snap, rerollOpp).ReasonCode,
                Is.EqualTo(DirectorRejectionCode.OpportunityNotEligible));

            var frozenOpp = CreateGrowthOpportunity("op:frozen", new[] { "Bleed_21" }, new[] { "Bleed_21" });
            frozenOpp.HasAlreadyFrozenResult = true;
            Assert.That(execSession.EvaluateOpportunity(snap, frozenOpp).ReasonCode,
                Is.EqualTo(DirectorRejectionCode.AlreadyFrozen));
        }

        [Test]
        public void ProposerRegistrationOrderInvariance_And_ReceiptIdempotencyAndConflictFreeze()
        {
            var profile = DirectorProfile.CreateBoundedGrowthExperiment("order.test", 12500, 2, 3, "IsolatedStudy");
            var proposerA = new StubProposer("proposer.alpha", "prop.a", priority: 100, need: 3, evidence: 2, dupRisk: 0, cost: 0, weightBps: 12000);
            var proposerB = new StubProposer("proposer.beta", "prop.b", priority: 100, need: 3, evidence: 2, dupRisk: 0, cost: 0, weightBps: 12500);

            var snap = CreateGrowthSnapshot("run-ord", "IsolatedStudy", 4, "Room_4", 400, "Bleed", 35, 50, false);
            var opp = CreateGrowthOpportunity("card:r4:0", new[] { "Bleed_21" }, new[] { "Bleed_21" });

            var s1 = new DirectorSession(profile, runId: "run-ord");
            s1.RegisterProposer(proposerA);
            s1.RegisterProposer(proposerB);
            var p1 = s1.EvaluateOpportunity(snap, opp);

            var s2 = new DirectorSession(profile, runId: "run-ord");
            s2.RegisterProposer(proposerB);
            s2.RegisterProposer(proposerA);
            var p2 = s2.EvaluateOpportunity(snap, opp);

            // Equal priority & utility -> deterministic ProposalId Ordinal ASC selects prop.a regardless of registration order.
            Assert.That(p1.ApprovedProposal.ProposalId, Is.EqualTo("prop.a"));
            Assert.That(p2.ApprovedProposal.ProposalId, Is.EqualTo("prop.a"));
            Assert.That(p1.InputDigest, Is.EqualTo(p2.InputDigest));

            // Reservation cancellation without side-effect releases quota cleanly.
            Assert.That(s1.TryReserve(p1, s1.State.StateRevision, 0, 4, out var res, out _), Is.True);
            Assert.That(s1.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-cancel",
                OpportunityKey = opp.OpportunityKey,
                ReservationId = res.ReservationId,
                Channel = "growth",
                Stage = DirectorReceiptStage.CancelledNoSideEffect,
                CommittedCombatRoomIndex = 4
            }), Is.True);
            Assert.That(s1.State.ActiveReservationCount, Is.EqualTo(0));
            Assert.That(s1.State.TotalGlobalSpends, Is.EqualTo(0));

            // Duplicate identical receipt is idempotent; conflicting duplicate freezes channel.
            var tx = new DirectorReceipt
            {
                TransactionId = "tx-dup",
                OpportunityKey = "card:r5:0",
                Channel = "growth",
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 5,
                TargetWasShown = true
            };
            Assert.That(s1.ApplyReceipt(tx), Is.True);
            Assert.That(s1.ApplyReceipt(tx), Is.True);
            Assert.That(s1.State.IsChannelConflicted("growth"), Is.False);

            var conflicting = new DirectorReceipt
            {
                TransactionId = "tx-dup",
                OpportunityKey = "card:r5:0",
                Channel = "growth",
                Stage = DirectorReceiptStage.CancelledNoSideEffect,
                CommittedCombatRoomIndex = 5,
                TargetWasShown = false
            };
            Assert.That(s1.ApplyReceipt(conflicting), Is.False);
            Assert.That(s1.State.IsChannelConflicted("growth"), Is.True);
            var blocked = s1.EvaluateOpportunity(snap, CreateGrowthOpportunity("card:r6:0", new[] { "Bleed_21" }, new[] { "Bleed_21" }));
            Assert.That(blocked.DecisionKind, Is.EqualTo(DirectorDecisionKind.BlockedByConflict));
        }

        [Test]
        public void DeterministicReplay_PinpointsFirstDivergence_And_NonPobSupplyRouteProposersWorkWithoutPob()
        {
            var proposers = new IDirectorProposer[] { new WithinTierAffinityProposer() };
            var steps = new List<DirectorReplayStep>
            {
                new()
                {
                    Snapshot = CreateGrowthSnapshot("run-rp", "IsolatedStudy", 3, "R3", 300, "Bleed", 20, 50, false),
                    Opportunity = CreateGrowthOpportunity("card:r3", new[] { "Bleed_21" }, new[] { "Bleed_21" }),
                    Receipts = new[]
                    {
                        new DirectorReceipt
                        {
                            TransactionId = "rp-1", OpportunityKey = "card:r3", Channel = "growth", TargetKey = "Bleed",
                            Stage = DirectorReceiptStage.Displayed, CommittedCombatRoomIndex = 3, RoomEpoch = 300,
                            WasEligibleInitialFreeOffer = true, HadReachableTargetCandidate = true, TargetWasShown = false
                        }
                    }
                },
                new()
                {
                    Snapshot = CreateGrowthSnapshot("run-rp", "IsolatedStudy", 4, "R4", 400, "Bleed", 20, 50, false),
                    Opportunity = CreateGrowthOpportunity("card:r4", new[] { "Bleed_21" }, new[] { "Bleed_21" }),
                    Receipts = new[]
                    {
                        new DirectorReceipt
                        {
                            TransactionId = "rp-2", OpportunityKey = "card:r4", Channel = "growth", TargetKey = "Bleed",
                            Stage = DirectorReceiptStage.Displayed, CommittedCombatRoomIndex = 4, RoomEpoch = 400,
                            WasEligibleInitialFreeOffer = true, HadReachableTargetCandidate = true, TargetWasShown = false
                        }
                    }
                },
                new()
                {
                    Snapshot = CreateGrowthSnapshot("run-rp", "IsolatedStudy", 5, "R5", 500, "Bleed", 20, 50, false),
                    Opportunity = CreateGrowthOpportunity("card:r5", new[] { "Bleed_21" }, new[] { "Bleed_21" }),
                }
            };

            var shadowProfile = DirectorProfile.CreateDefaultShadow("shadow");
            var execProfile = DirectorProfile.CreateBoundedGrowthExperiment("exec", 12500, 2, 3, "IsolatedStudy");
            var strictMissProfile = DirectorProfile.CreateBoundedGrowthExperiment("strict3", 12500, 3, 3, "IsolatedStudy");

            var repA = DirectorSession.Replay(null, steps, execProfile, proposers);
            var repB = DirectorSession.Replay(null, steps, strictMissProfile, proposers);
            var repShadow = DirectorSession.Replay(null, steps, shadowProfile, proposers);

            var diff = DirectorSession.CompareReplays(repA, repB);
            Assert.That(diff.DivergedCount, Is.EqualTo(1));
            Assert.That(diff.FirstDifference.StepIndex, Is.EqualTo(2));
            Assert.That(diff.FirstDifference.OpportunityKey, Is.EqualTo("card:r5"));
            Assert.That(repA.Plans[2].DecisionKind, Is.EqualTo(DirectorDecisionKind.ApprovedAction));
            Assert.That(repB.Plans[2].DecisionKind, Is.EqualTo(DirectorDecisionKind.Unchanged));
            Assert.That(repShadow.Plans[2].IsShadowOnly, Is.True);

            // Non-POB fictional Supply + Route arbitration proving zero POB coupling.
            var multiProfile = new DirectorProfile
            {
                ProfileId = "fictional.supply-route",
                Mode = DirectorExecutionMode.ExecuteBounded,
                AllowedExecuteRunModes = new List<string> { "FictionalRun" },
                AllowedChannels = new List<string> { "supply", "route" },
                AllowedActions = new List<DirectorActionKind> { DirectorActionKind.OptionalSupplyHint, DirectorActionKind.OptionalRouteHint },
                RollingWindowCombatRooms = 3,
                MaxGlobalOptionalUsesPerWindow = 1,
                MaxOptionalUsesPerChannelWindow = 1,
                CooldownCombatRooms = 2
            };
            var fictionalSession = new DirectorSession(multiProfile, runId: "fictional-1");
            fictionalSession.RegisterProposer(new StubProposer("supply.shop", "p.supply", 80, 3, 2, 0, 1, 10000, "supply", DirectorActionKind.OptionalSupplyHint));
            fictionalSession.RegisterProposer(new StubProposer("route.door", "p.route", 90, 3, 2, 0, 0, 10000, "route", DirectorActionKind.OptionalRouteHint));

            var supplySnap = new DirectorRunSnapshot { RunId = "fictional-1", ModeId = "FictionalRun", CommittedCombatRooms = 4, CurrentRoomEpoch = 40 };
            var supplyOpp = new DirectorOpportunity
            {
                OpportunityKey = "shop:4", Domain = "shop", Channel = "supply",
                AllowedActions = new[] { DirectorActionKind.OptionalSupplyHint }
            };
            var supplyPlan = fictionalSession.EvaluateOpportunity(supplySnap, supplyOpp);
            Assert.That(supplyPlan.DecisionKind, Is.EqualTo(DirectorDecisionKind.ApprovedAction));
            Assert.That(fictionalSession.TryReserve(supplyPlan, fictionalSession.State.StateRevision, 0, 4, out _, out _), Is.True);

            // Route opportunity in same window is suppressed by shared global quota!
            var routeOpp = new DirectorOpportunity
            {
                OpportunityKey = "door:5", Domain = "route", Channel = "route",
                AllowedActions = new[] { DirectorActionKind.OptionalRouteHint }
            };
            var routePlan = fictionalSession.EvaluateOpportunity(supplySnap, routeOpp);
            Assert.That(routePlan.DecisionKind, Is.EqualTo(DirectorDecisionKind.Unchanged));
            Assert.That(routePlan.ReasonCode, Is.EqualTo(DirectorRejectionCode.QuotaExhausted));
        }

        private static DirectorRunSnapshot CreateGrowthSnapshot(
            string runId, string modeId, int combatRooms, string roomId, long roomEpoch,
            string targetKey, int progress, int threshold, bool guaranteedShownInRoom) => new()
            {
                RunId = runId,
                ModeId = modeId,
                CommittedCombatRooms = combatRooms,
                CurrentRoomId = roomId,
                CurrentRoomEpoch = roomEpoch,
                TargetKey = targetKey,
                TargetProgressCurrent = progress,
                TargetProgressNextThreshold = threshold,
                HasReachableTargetCandidate = true,
                GuaranteedSupportShownInRoom = guaranteedShownInRoom
            };

        private static DirectorOpportunity CreateGrowthOpportunity(
            string key, IReadOnlyList<string> candidates, IReadOnlyList<string> matching) => new()
            {
                OpportunityKey = key,
                Domain = "cards",
                Channel = "growth",
                OperationKind = "initial_free_offer",
                IsInitialFreeOffer = true,
                CandidateIds = candidates,
                TargetMatchingCandidateIds = matching,
                AllowedActions = new[] { DirectorActionKind.WithinTierAffinity }
            };

        private sealed class StubProposer : IDirectorProposer
        {
            private readonly string _proposalId;
            private readonly int _priority;
            private readonly int _need;
            private readonly int _evidence;
            private readonly int _dupRisk;
            private readonly int _cost;
            private readonly int _weightBps;
            private readonly string _channel;
            private readonly DirectorActionKind _action;

            public string ProposerId { get; }

            public StubProposer(
                string proposerId, string proposalId, int priority, int need, int evidence, int dupRisk, int cost,
                int weightBps, string channel = "growth", DirectorActionKind action = DirectorActionKind.WithinTierAffinity)
            {
                ProposerId = proposerId;
                _proposalId = proposalId;
                _priority = priority;
                _need = need;
                _evidence = evidence;
                _dupRisk = dupRisk;
                _cost = cost;
                _weightBps = weightBps;
                _channel = channel;
                _action = action;
            }

            public void CollectProposals(
                DirectorRunSnapshot snapshot, DirectorOpportunity opportunity, DirectorStateReadOnlyView state,
                DirectorProfile profile, IList<DirectorProposal> output)
            {
                if (!string.Equals(opportunity.Channel, _channel, StringComparison.Ordinal)) return;
                output.Add(new DirectorProposal
                {
                    ProposalId = _proposalId,
                    ProposerId = ProposerId,
                    Domain = opportunity.Domain,
                    Channel = _channel,
                    ActionKind = _action,
                    Priority = _priority,
                    NeedScore = _need,
                    EvidenceScore = _evidence,
                    DuplicateRiskScore = _dupRisk,
                    CostScore = _cost,
                    RequestedWeightBasisPoints = _weightBps,
                    TargetCandidateIds = opportunity.TargetMatchingCandidateIds,
                    Summary = "Stub proposal"
                });
            }
        }
    }
}
