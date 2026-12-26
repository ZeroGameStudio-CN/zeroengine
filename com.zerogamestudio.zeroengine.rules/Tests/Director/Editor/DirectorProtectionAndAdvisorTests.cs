using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Director;

namespace ZeroEngine.Director.Tests
{
    public sealed class DirectorProtectionAndAdvisorTests
    {
        [Test]
        public void ProtectionWindow_FiltersRestoreCoalescesPreCombat_SeparatesRemainderAndIgnoresShopQuota()
        {
            var tracker = new ProtectionWindowTracker(maxNormalRoomsPerWindow: 2);

            // Restore and uncommitted milestones are ignored.
            Assert.That(tracker.RecordUpgradeMilestone(new UpgradeMilestone
            {
                MilestoneId = "restore-1",
                RunId = "run-a",
                RoomId = "R1",
                CommittedCombatRoomIndex = 1,
                IsCommittedRuntimeTransaction = true,
                IsRestoreOrMirror = true
            }), Is.Null);

            Assert.That(tracker.RecordUpgradeMilestone(new UpgradeMilestone
            {
                MilestoneId = "uncommitted-1",
                RunId = "run-a",
                RoomId = "R1",
                CommittedCombatRoomIndex = 1,
                IsCommittedRuntimeTransaction = false
            }), Is.Null);

            // Two pre-combat upgrades in same room coalesce into one window.
            var w1 = tracker.RecordUpgradeMilestone(new UpgradeMilestone
            {
                MilestoneId = "bleed-50",
                RunId = "run-a",
                RoomId = "R2",
                CommittedCombatRoomIndex = 2,
                Kind = UpgradeMilestoneKind.SynergyThresholdCross,
                Label = "Bleed 35->50",
                Tag = "bleed"
            });
            var w2 = tracker.RecordUpgradeMilestone(new UpgradeMilestone
            {
                MilestoneId = "crit-15",
                RunId = "run-a",
                RoomId = "R2",
                CommittedCombatRoomIndex = 2,
                Kind = UpgradeMilestoneKind.StatBreakthrough,
                Label = "Normal_1 +15% Crit",
                Tag = "crit"
            });
            Assert.That(w2, Is.SameAs(w1));
            Assert.That(w1.CoalescedCount, Is.EqualTo(2));

            // Upgrade-room remainder does not consume Room 1.
            tracker.ObserveRoom(new ProtectionRoomObservation
            {
                RoomId = "R2",
                CommittedCombatRoomIndex = 2,
                RoomKind = ProtectionWindowRoomKind.NormalBattle,
                IsRemainderOfUpgradeRoom = true,
                QualifiedAttempts = 1,
                TriggerCount = 1
            });
            Assert.That(w1.RemainderObservation, Is.Not.Null);
            Assert.That(w1.NormalRoomsObserved, Is.EqualTo(0));

            // Shop does not consume Room 1, only tracks wait.
            tracker.ObserveRoom(new ProtectionRoomObservation
            {
                RoomId = "Shop_1",
                CommittedCombatRoomIndex = 2,
                RoomKind = ProtectionWindowRoomKind.Shop,
                RoomDurationSeconds = 18.5
            });
            Assert.That(w1.NonBattleRoomsWaited, Is.EqualTo(1));
            Assert.That(w1.NonBattleWaitSeconds, Is.EqualTo(18.5).Within(1e-6));
            Assert.That(w1.NormalRoomsObserved, Is.EqualTo(0));

            // Room 1 and Room 2 complete the 2-normal-room window.
            tracker.ObserveRoom(new ProtectionRoomObservation
            {
                RoomId = "R3",
                CommittedCombatRoomIndex = 3,
                RoomKind = ProtectionWindowRoomKind.NormalBattle,
                QualifiedAttempts = 6,
                TriggerCount = 4,
                ClearTimeSeconds = 10.0,
                BaselineClearTimeSeconds = 12.5
            });
            Assert.That(w1.IsActive, Is.True);
            Assert.That(w1.NormalRoomsObserved, Is.EqualTo(1));

            tracker.ObserveRoom(new ProtectionRoomObservation
            {
                RoomId = "R4",
                CommittedCombatRoomIndex = 4,
                RoomKind = ProtectionWindowRoomKind.NormalBattle,
                QualifiedAttempts = 5,
                TriggerCount = 3
            });
            Assert.That(w1.IsActive, Is.False);
            Assert.That(w1.EndReason, Is.EqualTo(ProtectionWindowEndReason.CompletedTwoNormalRooms));
            Assert.That(tracker.CompletedWindows.Count, Is.EqualTo(1));
        }

        [Test]
        public void ProtectionWindow_DiagnosticTree_DistinguishesOpportunityTriggerPerceptionAndHealthy()
        {
            // Case 1: Immediate boss rate > 30% -> InspectOpportunityOrRoomOrder
            var bossTracker = new ProtectionWindowTracker();
            for (int i = 0; i < 5; i++)
            {
                bossTracker.RecordUpgradeMilestone(new UpgradeMilestone
                {
                    MilestoneId = $"m-boss-{i}",
                    RunId = $"run-{i}",
                    RoomId = "R5",
                    CommittedCombatRoomIndex = 5,
                    Tag = "late_spike"
                });
                bossTracker.ObserveRoom(new ProtectionRoomObservation
                {
                    RoomId = "Boss_1",
                    CommittedCombatRoomIndex = 6,
                    RoomKind = i < 2 ? ProtectionWindowRoomKind.Boss : ProtectionWindowRoomKind.NormalBattle,
                    QualifiedAttempts = i < 2 ? 0 : 4,
                    TriggerCount = i < 2 ? 0 : 3
                });
                bossTracker.CloseAllActive(ProtectionWindowEndReason.EndedByStageEnd);
            }
            var bossSummary = bossTracker.Summarize("late_spike", minSampleCount: 5);
            Assert.That(bossSummary.ImmediateBossRate, Is.EqualTo(0.4).Within(1e-6));
            Assert.That(bossSummary.RecommendedAction, Is.EqualTo(ProtectionWindowDiagnosticAction.InspectOpportunityOrRoomOrder));

            // Case 2: Strong clear-time gain (~20%) but blind perception < 65% -> ImproveFeedbackOnly
            var feedbackTracker = new ProtectionWindowTracker();
            for (int i = 0; i < 5; i++)
            {
                feedbackTracker.RecordUpgradeMilestone(new UpgradeMilestone
                {
                    MilestoneId = $"m-fb-{i}",
                    RunId = $"run-fb-{i}",
                    RoomId = "R2",
                    CommittedCombatRoomIndex = 2,
                    Tag = "bleed"
                });
                feedbackTracker.ObserveRoom(new ProtectionRoomObservation
                {
                    RoomId = "R3",
                    CommittedCombatRoomIndex = 3,
                    RoomKind = ProtectionWindowRoomKind.NormalBattle,
                    QualifiedAttempts = 5,
                    TriggerCount = 4,
                    ClearTimeSeconds = 8.0,
                    BaselineClearTimeSeconds = 10.0,
                    FeedbackPerceivedByBlindCheck = i == 0
                });
                feedbackTracker.CloseAllActive(ProtectionWindowEndReason.CompletedTwoNormalRooms);
            }
            var fbSummary = feedbackTracker.Summarize("bleed", minSampleCount: 5);
            Assert.That(fbSummary.MedianClearTimeReductionPct, Is.EqualTo(20.0).Within(1e-6));
            Assert.That(fbSummary.RecommendedAction, Is.EqualTo(ProtectionWindowDiagnosticAction.ImproveFeedbackOnly));
        }

        [Test]
        public void BuildAdvisor_CrossesBleedAndExtraSeries_DetectsPassiveBlockStatSaturationAndCombo()
        {
            var snapshot = new BuildSnapshotSpec
            {
                OwnedCandidateIds = new HashSet<string> { "Bleed_7", "Bow11" },
                SeriesProgress = new Dictionary<string, double>
                {
                    ["Bleed"] = 35.0,
                    ["BStrength"] = 0.0
                },
                SynergyThresholdsBySeries = new Dictionary<string, List<BuildSynergyThresholdSpec>>
                {
                    ["Bleed"] = new()
                    {
                        new BuildSynergyThresholdSpec
                        {
                            SeriesId = "Bleed",
                            SeriesDisplayName = "流血",
                            ThresholdValue = 50.0,
                            RewardSummary = "攻击+5%"
                        }
                    },
                    ["BStrength"] = new()
                    {
                        new BuildSynergyThresholdSpec
                        {
                            SeriesId = "BStrength",
                            SeriesDisplayName = "强体",
                            ThresholdValue = 15.0,
                            RewardSummary = "首档效果",
                            IsBlockedByPassive = true,
                            BlockerSourceLabel = "职业1-2被动"
                        }
                    }
                },
                StatsById = new Dictionary<string, BuildStatSnapshot>
                {
                    ["Attack"] = new BuildStatSnapshot
                    {
                        StatId = "Attack",
                        DisplayName = "攻击力",
                        BaseValue = 100.0,
                        ExistingModifiers = new List<BuildStatModifierSpec>
                        {
                            new() { StatId = "Attack", ModKind = BuildStatModKind.PercentAdd, Value = 0.50, Order = 200 }
                        }
                    },
                    ["CritChance"] = new BuildStatSnapshot
                    {
                        StatId = "CritChance",
                        DisplayName = "暴击率",
                        BaseValue = 0.25,
                        HardCap = 1.0,
                        SecondaryScopeLabel = "飞刃",
                        SecondaryCurrentValue = 1.0,
                        SecondaryHardCap = 1.0,
                        HasOverflowConversion = false
                    }
                },
                ComboRules = new List<BuildComboRuleSpec>
                {
                    new()
                    {
                        ComboId = "bow-charge-loop",
                        CandidateId = "Bow12",
                        RequiredOwnedIds = new List<string> { "Bow11" },
                        TargetScope = "weapon:bow",
                        Headline = "普攻转蓄力时可联动回层",
                        Detail = "已持有 Bow11，Bow12 触发蓄力箭时可触发回层循环。"
                    }
                }
            };

            // 1. Bleed_21 crosses Bleed 35->50 AND blocked BStrength 0->15, plus +5% additive on 150 -> 155 (+3.33%)
            var bleed21 = new BuildOfferCandidateSpec
            {
                CandidateId = "Bleed_21",
                DisplayName = "Bleed_21",
                MainSeriesId = "Bleed",
                ExtraSeriesIds = new List<string> { "Bleed", "BStrength" }, // Duplicate Bleed must not double-count!
                SynergyContribution = 15.0,
                StaticModifiers = new List<BuildStatModifierSpec>
                {
                    new() { StatId = "Attack", ModKind = BuildStatModKind.PercentAdd, Value = 0.05, Order = 200 }
                }
            };
            var repBleed = BuildAdviceEvaluator.EvaluateCandidate(snapshot, bleed21);
            Assert.That(repBleed.CrossedThresholdCount, Is.EqualTo(2));
            Assert.That(repBleed.BlockedThresholdCount, Is.EqualTo(1));
            Assert.That(repBleed.PrimaryEntry.Kind, Is.EqualTo(BuildAdviceKind.SynergyThresholdCross));
            var statEntry = repBleed.Entries.Find(e => e.Kind == BuildAdviceKind.StatMarginalGain);
            Assert.That(statEntry, Is.Not.Null);
            Assert.That(statEntry.BeforeValue, Is.EqualTo(150.0).Within(1e-6));
            Assert.That(statEntry.AfterValue, Is.EqualTo(155.0).Within(1e-6));
            Assert.That(statEntry.NetRelativeGainPct, Is.EqualTo(3.333333).Within(1e-3));

            // 2. Normal_1 (+15% crit) warns FlyingBlade crit is already capped while base attacks still benefit
            var normal1 = new BuildOfferCandidateSpec
            {
                CandidateId = "Normal_1",
                DisplayName = "Normal_1",
                StaticModifiers = new List<BuildStatModifierSpec>
                {
                    new() { StatId = "CritChance", ModKind = BuildStatModKind.Flat, Value = 0.15, Order = 100 }
                }
            };
            var repNormal1 = BuildAdviceEvaluator.EvaluateCandidate(snapshot, normal1);
            Assert.That(repNormal1.HasSaturationWarning, Is.True);
            Assert.That(repNormal1.PrimaryEntry.Kind, Is.EqualTo(BuildAdviceKind.StatSaturationWarning));
            Assert.That(repNormal1.PrimaryEntry.EvidenceLevel, Is.EqualTo(BuildAdviceEvidenceLevel.ConditionallyProvable));

            // 3. Bow12 detects Bow11 combo strictly because Bow11 is owned
            var bow12 = new BuildOfferCandidateSpec { CandidateId = "Bow12", DisplayName = "Bow12" };
            var repBow12 = BuildAdviceEvaluator.EvaluateCandidate(snapshot, bow12);
            Assert.That(repBow12.HasMechanicCombo, Is.True);
            Assert.That(repBow12.PrimaryEntry.Kind, Is.EqualTo(BuildAdviceKind.MechanicCombo));
        }

        [Test]
        public void DirectorSession_EnforcesHardGuardsOverActiveReservation_BindsReceiptAndComparesTargetSets()
        {
            var profile = DirectorProfile.CreateBoundedGrowthExperiment(
                profileId: "test.director.bounded",
                allowedExecuteRunModes: new[] { "director_preview" });
            var session = new DirectorSession(profile, runId: "run-1");
            session.RegisterProposer(new WithinTierAffinityProposer());
            session.State.SetConsecutiveMisses("Bleed", 2);

            var snap = new DirectorRunSnapshot
            {
                RunId = "run-1",
                ModeId = "director_preview",
                CommittedCombatRooms = 1,
                CurrentRoomId = "R1",
                CurrentRoomEpoch = 101,
                TargetKey = "Bleed",
                TargetProgressCurrent = 35,
                TargetProgressNextThreshold = 50,
                HasReachableTargetCandidate = true,
                HasRequiredEvidence = true
            };
            var opp = new DirectorOpportunity
            {
                OpportunityKey = "r1:card",
                Domain = "card_offer",
                Channel = "growth",
                ExpectedOfferRevision = 1,
                IsInitialFreeOffer = true,
                TargetMatchingCandidateIds = new[] { "Bleed_1" }
            };

            var plan1 = session.EvaluateOpportunity(snap, opp);
            Assert.That(plan1.ShouldModifyDomain, Is.True);
            Assert.That(session.TryReserve(plan1, session.State.StateRevision, 1, 1, out var res1, out _), Is.True);

            // I06: Active reservation cache MUST NOT bypass newly restricted/reroll/frozen context.
            snap.IsMultiplayer = true;
            var blockedMp = session.EvaluateOpportunity(snap, opp);
            Assert.That(blockedMp.ShouldModifyDomain, Is.False);
            Assert.That(blockedMp.ReasonCode, Is.EqualTo(DirectorRejectionCode.RestrictedRunContext));
            snap.IsMultiplayer = false;

            opp.IsPaidOrReroll = true;
            var blockedReroll = session.EvaluateOpportunity(snap, opp);
            Assert.That(blockedReroll.ShouldModifyDomain, Is.False);
            opp.IsPaidOrReroll = false;

            // F05: Active reservation cache MUST NOT bypass revoked AllowedActions.
            var origActions = opp.AllowedActions;
            opp.AllowedActions = System.Array.Empty<DirectorActionKind>();
            var blockedAction = session.EvaluateOpportunity(snap, opp);
            Assert.That(blockedAction.ShouldModifyDomain, Is.False);
            opp.AllowedActions = origActions;

            // I07 + F07: Wrong ReservationId must return false, NOT consume res1, NOT mutate miss counter, and NOT pollute idempotency history.
            int missesBeforeWrong = session.State.GetConsecutiveMisses("Bleed");
            Assert.That(session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-wrong-res",
                RunId = "run-1",
                OpportunityKey = "r1:card",
                ReservationId = "res:wrong",
                TargetKey = "Bleed",
                WasEligibleInitialFreeOffer = true,
                HadReachableTargetCandidate = true,
                TargetWasShown = false,
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 1,
                RoomEpoch = 101
            }), Is.False);
            Assert.That(res1.IsConsumed, Is.False);
            Assert.That(session.State.GetConsecutiveMisses("Bleed"), Is.EqualTo(missesBeforeWrong));
            // Reusing the exact same TransactionId ("tx-wrong-res") with a valid cancellation MUST succeed
            // (not rejected as conflict), proving the rejected wrong-reservation receipt never polluted ProcessedReceiptDigests.
            Assert.That(session.State.IsChannelConflicted("growth"), Is.False);
            Assert.That(session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-wrong-res",
                RunId = "run-1",
                OpportunityKey = "r1:card",
                ReservationId = res1.ReservationId,
                Stage = DirectorReceiptStage.CancelledNoSideEffect,
                CommittedCombatRoomIndex = 1,
                RoomEpoch = 101
            }), Is.True);
            Assert.That(session.State.IsChannelConflicted("growth"), Is.False);

            // R3-I04: Cancelled terminal reservation MUST reject a late same-room Displayed receipt
            // without mutating consecutive misses or polluting ProcessedReceiptDigests!
            int missesBeforeCancelledLate = session.State.GetConsecutiveMisses("Bleed");
            Assert.That(session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-after-cancel-same-room",
                RunId = "run-1",
                OpportunityKey = "r1:card",
                ReservationId = res1.ReservationId,
                DomainVersion = 1,
                TargetKey = "Bleed",
                WasEligibleInitialFreeOffer = true,
                HadReachableTargetCandidate = true,
                TargetWasShown = true,
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 1,
                RoomEpoch = 101
            }), Is.False);
            Assert.That(session.State.GetConsecutiveMisses("Bleed"), Is.EqualTo(missesBeforeCancelledLate));

            opp.ExpectedOfferRevision = 2;
            var plan2 = session.EvaluateOpportunity(snap, opp);
            Assert.That(plan2.ShouldModifyDomain, Is.True);
            Assert.That(session.TryReserve(plan2, session.State.StateRevision, 2, 1, out var res2, out _), Is.True);

            // R3-I04 + R3-M04: Advancing to Room 102 with NO receipt expires Room 101's unreceipted res2
            // BEFORE EvaluateOpportunity checks quota, AND a subsequent late original-room Displayed for res2 is rejected!
            var room2Snap = new DirectorRunSnapshot
            {
                RunId = "run-1",
                ModeId = "director_preview",
                CommittedCombatRooms = 2,
                CurrentRoomId = "R2",
                CurrentRoomEpoch = 102,
                TargetKey = "Bleed",
                TargetProgressCurrent = 40,
                TargetProgressNextThreshold = 60,
                HasReachableTargetCandidate = true,
                HasRequiredEvidence = true
            };
            var room2Opp = new DirectorOpportunity
            {
                OpportunityKey = "r2:fresh",
                Domain = "card_offer",
                Channel = "growth",
                ExpectedOfferRevision = 1,
                IsInitialFreeOffer = true,
                TargetMatchingCandidateIds = new[] { "B1" }
            };
            var room2Plan = session.EvaluateOpportunity(room2Snap, room2Opp);
            Assert.That(res2.IsActive, Is.False, "Entering Room 102 must auto-expire unreceipted Room 101 reservation.");
            Assert.That(room2Plan.ShouldModifyDomain, Is.True, "Expired unreceipted Room 101 reservation must NOT block Room 102 quota.");

            int missesBeforeExpiredOrigRoom = session.State.GetConsecutiveMisses("Bleed");
            Assert.That(session.ApplyReceipt(new DirectorReceipt
            {
                TransactionId = "tx-expired-orig-room",
                RunId = "run-1",
                OpportunityKey = "r1:card",
                ReservationId = res2.ReservationId,
                DomainVersion = 2,
                TargetKey = "Bleed",
                WasEligibleInitialFreeOffer = true,
                HadReachableTargetCandidate = true,
                TargetWasShown = true,
                Stage = DirectorReceiptStage.Displayed,
                CommittedCombatRoomIndex = 1,
                RoomEpoch = 101
            }), Is.False, "Auto-expired reservation must reject late Displayed even when preserving original RoomEpoch 101.");
            Assert.That(session.State.GetConsecutiveMisses("Bleed"), Is.EqualTo(missesBeforeExpiredOrigRoom));
            Assert.That(session.State.TotalGlobalSpends, Is.EqualTo(0));

            // F09 + R3-I05: Replay with null baselineState, EMPTY RunId on recorded receipts, duplicate Displayed,
            // AND subsequent Committed pick receipt must remap persistently without conflict or failure!
            var replaySnap = new DirectorRunSnapshot
            {
                RunId = "run-replay-A",
                ModeId = "director_preview",
                CommittedCombatRooms = 1,
                CurrentRoomId = "R1",
                CurrentRoomEpoch = 201,
                TargetKey = "Bleed",
                TargetProgressCurrent = 35,
                TargetProgressNextThreshold = 50,
                HasReachableTargetCandidate = true,
                HasRequiredEvidence = true
            };
            var replayMiss1 = new DirectorOpportunity { OpportunityKey = "m1", Domain = "card_offer", Channel = "growth", ExpectedOfferRevision = 1, IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "B1" } };
            var replayMiss2 = new DirectorOpportunity { OpportunityKey = "m2", Domain = "card_offer", Channel = "growth", ExpectedOfferRevision = 1, IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "B1" } };
            var replayHit3 = new DirectorOpportunity { OpportunityKey = "h3", Domain = "card_offer", Channel = "growth", ExpectedOfferRevision = 1, IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "B1" } };
            var liveSession = new DirectorSession(profile, runId: "run-replay-A");
            liveSession.RegisterProposer(new WithinTierAffinityProposer());
            liveSession.EvaluateOpportunity(replaySnap, replayMiss1);
            var recM1 = new DirectorReceipt { TransactionId = "rm1", RunId = string.Empty, OpportunityKey = "m1", TargetKey = "Bleed", Stage = DirectorReceiptStage.Displayed, WasEligibleInitialFreeOffer = true, HadReachableTargetCandidate = true, TargetWasShown = false, CommittedCombatRoomIndex = 1, RoomEpoch = 201 };
            liveSession.ApplyReceipt(recM1);
            liveSession.EvaluateOpportunity(replaySnap, replayMiss2);
            var recM2 = new DirectorReceipt { TransactionId = "rm2", RunId = string.Empty, OpportunityKey = "m2", TargetKey = "Bleed", Stage = DirectorReceiptStage.Displayed, WasEligibleInitialFreeOffer = true, HadReachableTargetCandidate = true, TargetWasShown = false, CommittedCombatRoomIndex = 1, RoomEpoch = 201 };
            liveSession.ApplyReceipt(recM2);
            var livePlan3 = liveSession.EvaluateOpportunity(replaySnap, replayHit3);
            Assert.That(liveSession.TryReserve(livePlan3, liveSession.State.StateRevision, 1, 1, out var liveRes3, out _), Is.True);
            var recH3 = new DirectorReceipt { TransactionId = "rh3", RunId = string.Empty, OpportunityKey = "h3", ReservationId = liveRes3.ReservationId, DomainVersion = 1, TargetKey = "Bleed", Stage = DirectorReceiptStage.Displayed, WasEligibleInitialFreeOffer = true, HadReachableTargetCandidate = true, TargetWasShown = true, CommittedCombatRoomIndex = 1, RoomEpoch = 201 };
            var recH3Pick = new DirectorReceipt { TransactionId = "rh3-pick", RunId = string.Empty, OpportunityKey = "h3", ReservationId = liveRes3.ReservationId, DomainVersion = 1, TargetKey = "Bleed", Stage = DirectorReceiptStage.Committed, WasEligibleInitialFreeOffer = true, HadReachableTargetCandidate = true, TargetWasPicked = true, CommittedCombatRoomIndex = 1, RoomEpoch = 201 };
            Assert.That(liveSession.ApplyReceipt(recH3), Is.True);
            Assert.That(liveSession.ApplyReceipt(recH3), Is.True, "Duplicate identical Displayed must be idempotent live.");
            Assert.That(liveSession.ApplyReceipt(recH3Pick), Is.True, "Post-display Committed pick on consumed reservation must succeed live.");
            Assert.That(liveSession.State.TotalGlobalSpends, Is.EqualTo(1));
            Assert.That(liveSession.State.IsChannelConflicted("growth"), Is.False);

            var replaySteps3 = new[]
            {
                new DirectorReplayStep { Snapshot = replaySnap, Opportunity = replayMiss1, Receipts = new[] { recM1 } },
                new DirectorReplayStep { Snapshot = replaySnap, Opportunity = replayMiss2, Receipts = new[] { recM2 } },
                new DirectorReplayStep { Snapshot = replaySnap, Opportunity = replayHit3, Receipts = new[] { recH3, recH3, recH3Pick } }
            };
            var replaySteps4 = new[]
            {
                replaySteps3[0],
                replaySteps3[1],
                replaySteps3[2],
                new DirectorReplayStep { Receipts = new[] { new DirectorReceipt { TransactionId = "orphan-fail", RunId = "run-replay-A", OpportunityKey = "ghost", ReservationId = "res:missing", Stage = DirectorReceiptStage.Displayed } } }
            };
            var replayed3 = DirectorSession.Replay(null, replaySteps3, profile, new IDirectorProposer[] { new WithinTierAffinityProposer() });
            var replayed4 = DirectorSession.Replay(null, replaySteps4, profile, new IDirectorProposer[] { new WithinTierAffinityProposer() });
            Assert.That(replayed3.FinalState.RunId, Is.EqualTo("run-replay-A"));
            Assert.That(replayed3.FinalState.TotalGlobalSpends, Is.EqualTo(1));
            Assert.That(replayed3.FinalState.ActiveReservationCount, Is.EqualTo(0));
            Assert.That(replayed3.FinalState.IsChannelConflicted("growth"), Is.False, "Replayed duplicate empty-RunId Displayed must NOT conflict.");
            Assert.That(replayed3.StepOutcomes[2].ReceiptsAppliedCount, Is.EqualTo(3));
            Assert.That(replayed3.StepOutcomes[2].ReceiptsFailedCount, Is.EqualTo(0));
            Assert.That(replayed4.StepOutcomes.Count, Is.EqualTo(4), "Receipt-only step must emit an outcome.");
            Assert.That(replayed4.StepOutcomes[3].ReceiptsFailedCount, Is.EqualTo(1));

            // R3-I06: CompareReplays MUST flag a missing failed receipt step (3-step vs 4-step) AND keep step alignment
            // when a receipt-only step is inserted in the middle!
            var cmpMissingStep = DirectorSession.CompareReplays(replayed3, replayed4);
            Assert.That(cmpMissingStep.DivergedCount, Is.EqualTo(1), "Omitting a failed receipt-only step must be reported as a divergence.");
            Assert.That(cmpMissingStep.FirstDifference.StepIndex, Is.EqualTo(3));

            var midReceiptStep = new DirectorReplayStep
            {
                Receipts = new[] { new DirectorReceipt { TransactionId = "mid-forge", RunId = "run-replay-A", OpportunityKey = "forge:mid", Stage = DirectorReceiptStage.Displayed, GuaranteedSupportShown = false, CommittedCombatRoomIndex = 1, RoomEpoch = 201 } }
            };
            var alignedA = new[]
            {
                replaySteps3[0],
                midReceiptStep,
                new DirectorReplayStep { Snapshot = replaySnap, Opportunity = new DirectorOpportunity { OpportunityKey = "cmp:end", Domain = "card_offer", Channel = "growth", IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "Card_X" } } }
            };
            var alignedB = new[]
            {
                replaySteps3[0],
                midReceiptStep,
                new DirectorReplayStep { Snapshot = replaySnap, Opportunity = new DirectorOpportunity { OpportunityKey = "cmp:end", Domain = "card_offer", Channel = "growth", IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "Card_Y" } } }
            };
            var alignBase = new DirectorState { RunId = "run-replay-A" };
            // Start at 1 miss so Step 0 brings misses to 2 (without spending quota), Step 1 is receipt-only,
            // and Step 2 is the first approved step diverging on Card_X vs Card_Y at StepIndex == 2!
            alignBase.SetConsecutiveMisses("Bleed", 1);
            var repAlignA = DirectorSession.Replay(alignBase, alignedA, profile, new IDirectorProposer[] { new WithinTierAffinityProposer() });
            var repAlignB = DirectorSession.Replay(alignBase, alignedB, profile, new IDirectorProposer[] { new WithinTierAffinityProposer() });
            var cmpAligned = DirectorSession.CompareReplays(repAlignA, repAlignB);
            Assert.That(cmpAligned.DivergedCount, Is.EqualTo(1));
            Assert.That(cmpAligned.FirstDifference.StepIndex, Is.EqualTo(2), "Middle receipt-only step must NOT shift later plan divergence onto the wrong step index.");

            // R3-M05: Long-run pruning must shrink OpportunitySequenceOrder alongside OpportunitySequences (and Clone()).
            var longSession = new DirectorSession(profile, runId: "run-long-bound");
            longSession.RegisterProposer(new WithinTierAffinityProposer());
            for (int r = 1; r <= 1200; r++)
            {
                longSession.State.SetConsecutiveMisses("Bleed", 2);
                var lsSnap = new DirectorRunSnapshot
                {
                    RunId = "run-long-bound", ModeId = "director_preview", CommittedCombatRooms = r,
                    CurrentRoomId = $"R{r}", CurrentRoomEpoch = r, TargetKey = "Bleed",
                    TargetProgressCurrent = 40, TargetProgressNextThreshold = 60,
                    HasReachableTargetCandidate = true, HasRequiredEvidence = true
                };
                var lsOpp = new DirectorOpportunity { OpportunityKey = $"long:{r}", Domain = "card_offer", Channel = "growth", ExpectedOfferRevision = 1, IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "B1" } };
                var lp = longSession.EvaluateOpportunity(lsSnap, lsOpp);
                if (lp.ShouldModifyDomain && longSession.TryReserve(lp, longSession.State.StateRevision, 1, r, out var lr, out _))
                {
                    longSession.ApplyReceipt(new DirectorReceipt { TransactionId = $"ltx:{r}", RunId = "run-long-bound", OpportunityKey = $"long:{r}", ReservationId = lr.ReservationId, DomainVersion = 1, Stage = DirectorReceiptStage.Displayed, CommittedCombatRoomIndex = r, RoomEpoch = r });
                }
            }
            var clonedLong = longSession.State.Clone();
            var seqField = typeof(DirectorState).GetField("OpportunitySequences",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var orderField = typeof(DirectorState).GetField("OpportunitySequenceOrder",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var seqDict = (System.Collections.IDictionary)seqField.GetValue(longSession.State);
            var orderQueue = (System.Collections.ICollection)orderField.GetValue(longSession.State);
            var clonedOrderQueue = (System.Collections.ICollection)orderField.GetValue(clonedLong);
            Assert.That(seqDict.Count, Is.LessThanOrEqualTo(DirectorState.MaxRetainedOpportunitySequences));
            Assert.That(orderQueue.Count, Is.LessThanOrEqualTo(DirectorState.MaxRetainedOpportunitySequences));
            Assert.That(clonedOrderQueue.Count, Is.EqualTo(orderQueue.Count));

            // I09: CompareReplays MUST detect different TargetCandidateIds even when ProposalId & weight match.
            var stepsA = new[]
            {
                new DirectorReplayStep
                {
                    Snapshot = snap,
                    Opportunity = new DirectorOpportunity
                    {
                        OpportunityKey = "r1:cmp", Domain = "card_offer", Channel = "growth",
                        IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "Card_X" }
                    }
                }
            };
            var stepsB = new[]
            {
                new DirectorReplayStep
                {
                    Snapshot = snap,
                    Opportunity = new DirectorOpportunity
                    {
                        OpportunityKey = "r1:cmp", Domain = "card_offer", Channel = "growth",
                        IsInitialFreeOffer = true, TargetMatchingCandidateIds = new[] { "Card_Y" }
                    }
                }
            };
            var baseState = new DirectorState { RunId = "run-1" };
            baseState.SetConsecutiveMisses("Bleed", 2);
            var repA = DirectorSession.Replay(baseState, stepsA, profile, new IDirectorProposer[] { new WithinTierAffinityProposer() });
            var repB = DirectorSession.Replay(baseState, stepsB, profile, new IDirectorProposer[] { new WithinTierAffinityProposer() });
            var cmp = DirectorSession.CompareReplays(repA, repB);
            Assert.That(cmp.DivergedCount, Is.EqualTo(1));
        }

        [Test]
        public void ProtectionWindow_EnforcesBoundsPerWindowRemainderDedupeDeathAlertAndDistinctBossMetrics()
        {
            // M01: >2 rooms rejected cleanly
            Assert.Throws<System.ArgumentOutOfRangeException>(() => new ProtectionWindowTracker(maxNormalRoomsPerWindow: 3));

            // I14: Per-window remainder isolation + room deduplication + secondary merged tag lookup
            var tracker = new ProtectionWindowTracker(maxNormalRoomsPerWindow: 2);
            var wA = tracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = "mA", RunId = "r1", RoomId = "R1", CommittedCombatRoomIndex = 1, Tag = "tagA" });
            var wB = tracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = "mB", RunId = "r1", RoomId = "R2", CommittedCombatRoomIndex = 2, WasInActiveCombat = true, Tag = "tagB" });
            Assert.That(wA.HasConfoundedUpgrades, Is.True);

            var r2Obs = new ProtectionRoomObservation
            {
                RunId = "r1", RoomEpoch = 2, RoomId = "R2", CommittedCombatRoomIndex = 2,
                RoomKind = ProtectionWindowRoomKind.NormalBattle, IsRemainderOfUpgradeRoom = true,
                QualifiedAttempts = 4, TriggerCount = 3, ClearTimeSeconds = 10, BaselineClearTimeSeconds = 12
            };
            tracker.ObserveRoom(r2Obs);
            // Duplicate dispatch must be ignored.
            tracker.ObserveRoom(r2Obs);
            Assert.That(wA.NormalRoomsObserved, Is.EqualTo(1), "Older window A must observe R2 as Room1.");
            Assert.That(wB.NormalRoomsObserved, Is.EqualTo(0), "Window B upgraded in R2 must record R2 as Remainder only.");
            Assert.That(wB.RemainderObservation, Is.Not.Null);

            // M02: Shop -> Boss counts in BossBeforeFirstNormalRoomRate, NOT ImmediateBossRate
            var bossShop = new ProtectionWindowTracker(2);
            bossShop.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = "sb", RunId = "r2", RoomId = "R1", CommittedCombatRoomIndex = 1, Tag = "shopboss" });
            bossShop.ObserveRoom(new ProtectionRoomObservation { RunId = "r2", RoomEpoch = 2, RoomId = "Shop", CommittedCombatRoomIndex = 1, RoomKind = ProtectionWindowRoomKind.Shop });
            bossShop.ObserveRoom(new ProtectionRoomObservation { RunId = "r2", RoomEpoch = 3, RoomId = "Boss", CommittedCombatRoomIndex = 2, RoomKind = ProtectionWindowRoomKind.Boss });
            var sbSum = bossShop.Summarize("shopboss", minSampleCount: 1);
            Assert.That(sbSum.BossBeforeFirstNormalRoomRate, Is.EqualTo(1.0).Within(1e-6));
            Assert.That(sbSum.ImmediateBossRate, Is.EqualTo(0.0).Within(1e-6));

            // I15: All-dead rooms (ClearTime=0) MUST NOT report 100% speedup or KeepAsIs
            var deadTracker = new ProtectionWindowTracker(2);
            for (int i = 0; i < 5; i++)
            {
                deadTracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = $"d-{i}", RunId = $"rd-{i}", RoomId = "R1", CommittedCombatRoomIndex = 1, Tag = "dead" });
                deadTracker.ObserveRoom(new ProtectionRoomObservation
                {
                    RunId = $"rd-{i}", RoomEpoch = 2, RoomId = "R2", CommittedCombatRoomIndex = 2,
                    RoomKind = ProtectionWindowRoomKind.NormalBattle, QualifiedAttempts = 5, TriggerCount = 4,
                    BaselineClearTimeSeconds = 10.0, ClearTimeSeconds = 0.0, PlayerDied = true
                });
            }
            var deadSum = deadTracker.Summarize("dead", minSampleCount: 5);
            Assert.That(deadSum.ValidClearTimeSampleCount, Is.EqualTo(0));
            Assert.That(deadSum.DeathRate, Is.EqualTo(1.0).Within(1e-6));
            Assert.That(deadSum.RecommendedAction, Is.EqualTo(ProtectionWindowDiagnosticAction.InspectSurvivalOrDifficulty));

            // F18: Healthy combat with 0 blind perception samples MUST NOT return KeepAsIs;
            // aborted/reloaded windows with zero room observations MUST NOT pollute OpportunityRate denominator.
            var unblindTracker = new ProtectionWindowTracker(2);
            for (int i = 0; i < 5; i++)
            {
                unblindTracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = $"ub-{i}", RunId = $"rub-{i}", RoomId = "R1", RoomEpoch = 1, CommittedCombatRoomIndex = 1, Tag = "ub" });
                unblindTracker.ObserveRoom(new ProtectionRoomObservation
                {
                    RunId = $"rub-{i}", RoomEpoch = 2, RoomId = "R2", CommittedCombatRoomIndex = 2,
                    RoomKind = ProtectionWindowRoomKind.NormalBattle, QualifiedAttempts = 5, TriggerCount = 5,
                    BaselineClearTimeSeconds = 10.0, ClearTimeSeconds = 7.5, FeedbackPerceivedByBlindCheck = null
                });
            }
            for (int i = 0; i < 3; i++)
                unblindTracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = $"ab-{i}", RunId = $"rab-{i}", RoomId = "R1", RoomEpoch = 1, CommittedCombatRoomIndex = 1, Tag = "ub" });
            unblindTracker.CloseAllActive(ProtectionWindowEndReason.EndedByAbortOrReload);
            var ubSum = unblindTracker.Summarize("ub", minSampleCount: 5);
            Assert.That(ubSum.EvaluatedWindowCount, Is.EqualTo(5));
            Assert.That(ubSum.AbortedUnobservedCount, Is.EqualTo(3));
            Assert.That(ubSum.OpportunityRate, Is.EqualTo(1.0).Within(1e-6));
            Assert.That(ubSum.RecommendedAction, Is.EqualTo(ProtectionWindowDiagnosticAction.InsufficientSamples));

            // F11: In-battle upgrade whose CommittedCombatRoomIndex increments on clear still matches Remainder by RoomEpoch!
            var epochTracker = new ProtectionWindowTracker(2);
            var wPrev = epochTracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = "p1", RunId = "re", RoomId = "R1", RoomEpoch = 10, CommittedCombatRoomIndex = 1, Tag = "ep" });
            var wMid = epochTracker.RecordUpgradeMilestone(new UpgradeMilestone { MilestoneId = "p2", RunId = "re", RoomId = "R2", RoomEpoch = 20, CommittedCombatRoomIndex = 1, WasInActiveCombat = true, Tag = "ep" });
            epochTracker.ObserveRoom(new ProtectionRoomObservation
            {
                RunId = "re", RoomEpoch = 20, RoomId = "R2", CommittedCombatRoomIndex = 2,
                RoomKind = ProtectionWindowRoomKind.NormalBattle, IsRemainderOfUpgradeRoom = true,
                QualifiedAttempts = 4, TriggerCount = 3, ClearTimeSeconds = 9, BaselineClearTimeSeconds = 12
            });
            Assert.That(wMid.RemainderObservation, Is.Not.Null);
            Assert.That(wMid.Room1, Is.Null);
            Assert.That(wPrev.Room1, Is.Not.Null);

            // F16: Verify original-arity public constructors & methods still resolve cleanly by reflection!
            Assert.That(typeof(ProtectionWindowTracker).GetConstructor(new[] { typeof(int) }), Is.Not.Null);
            Assert.That(typeof(DirectorReservation).GetConstructor(new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(string),
                typeof(int), typeof(int), typeof(int), typeof(DirectorDecisionPlan)
            }), Is.Not.Null);
            Assert.That(typeof(DirectorReplayReport).GetConstructor(new[]
            {
                typeof(string), typeof(string), typeof(System.Collections.Generic.IReadOnlyList<DirectorDecisionPlan>), typeof(DirectorState)
            }), Is.Not.Null);
            Assert.That(typeof(BuildAdviceEvaluator).GetMethod(
                nameof(BuildAdviceEvaluator.EvaluateOrderedStat),
                new[] { typeof(double), typeof(System.Collections.Generic.IReadOnlyList<BuildStatModifierSpec>), typeof(bool), typeof(double?) }), Is.Not.Null);

            // F17: Partial precomputed input (only Before, no After) MUST NOT bypass existing dynamic suppression!
            var partialSnap = new BuildSnapshotSpec
            {
                StatsById = new System.Collections.Generic.Dictionary<string, BuildStatSnapshot>
                {
                    ["AttackDamage"] = new BuildStatSnapshot
                    {
                        StatId = "AttackDamage",
                        DisplayName = "攻击力",
                        BaseValue = 100,
                        PrecomputedBeforeValue = 200,
                        PrecomputedAfterValue = null,
                        ExistingModifiers = new System.Collections.Generic.List<BuildStatModifierSpec>
                        {
                            new BuildStatModifierSpec { StatId = "AttackDamage", IsDynamicFormula = true }
                        }
                    }
                }
            };
            var partialCand = new BuildOfferCandidateSpec
            {
                CandidateId = "partial_test",
                StaticModifiers = new System.Collections.Generic.List<BuildStatModifierSpec>
                {
                    new BuildStatModifierSpec { StatId = "AttackDamage", ModKind = BuildStatModKind.Flat, Value = 10, Order = 100 }
                }
            };
            var partialReport = BuildAdviceEvaluator.EvaluateCandidate(partialSnap, partialCand);
            Assert.That(partialReport.Entries.Exists(e => e.Kind == BuildAdviceKind.StatMarginalGain), Is.False,
                "Partial precomputed input must never fabricate a static gain when existing dynamic modifiers are present.");
        }

        [Test]
        public void BuildAdvisor_PrioritizesBlockerOverSynergy_SuppressesMixedDynamicStat_AndFixesSaturationEdgeCases()
        {
            var snap = new BuildSnapshotSpec
            {
                SeriesProgress = new Dictionary<string, double> { ["Bleed"] = 35.0 },
                SynergyThresholdsBySeries = new Dictionary<string, List<BuildSynergyThresholdSpec>>
                {
                    ["Bleed"] = new() { new BuildSynergyThresholdSpec { SeriesId = "Bleed", SeriesDisplayName = "流血", ThresholdValue = 50.0, RewardSummary = "攻击+5%" } }
                },
                StatsById = new Dictionary<string, BuildStatSnapshot>
                {
                    ["Crit"] = new BuildStatSnapshot
                    {
                        StatId = "Crit", DisplayName = "暴击率", BaseValue = 0.30, HardCap = 1.0,
                        SecondaryScopeLabel = "飞刃", SecondaryCurrentValue = 1.0, SecondaryHardCap = 1.0
                    },
                    ["OverCap"] = new BuildStatSnapshot
                    {
                        StatId = "OverCap", DisplayName = "过溢", BaseValue = 1.20, HardCap = 1.0
                    }
                }
            };

            // I19: Card ability blocker MUST remain primary even when unblocked synergy crosses.
            var blockedCard = new BuildOfferCandidateSpec
            {
                CandidateId = "Bleed_21", MainSeriesId = "Bleed", SynergyContribution = 15.0,
                IsCardAbilityBlocked = true, CardAbilityBlockerSource = "职业1-2被动"
            };
            var repBlocked = BuildAdviceEvaluator.EvaluateCandidate(snap, blockedCard);
            Assert.That(repBlocked.PrimaryEntry.Kind, Is.EqualTo(BuildAdviceKind.AbilityInstallBlocked));
            Assert.That(repBlocked.PrimaryEntry.Headline, Does.Contain("职业1-2被动"));
            Assert.That(repBlocked.PrimaryEntry.Headline, Does.Contain("流血 35→50"));

            // I18: Mixed static + dynamic formula on same stat MUST suppress incomplete StatMarginalGain.
            var mixedDynamic = new BuildOfferCandidateSpec
            {
                CandidateId = "Dyn_1",
                StaticModifiers = new List<BuildStatModifierSpec>
                {
                    new() { StatId = "Crit", ModKind = BuildStatModKind.Flat, Value = 0.10, Order = 100 },
                    new() { StatId = "Crit", ModKind = BuildStatModKind.Flat, Value = 0.0, Order = 200, IsDynamicFormula = true }
                }
            };
            var repDyn = BuildAdviceEvaluator.EvaluateCandidate(snap, mixedDynamic);
            Assert.That(repDyn.UsedFallbackCopyOnly, Is.True);

            // M03: Negative delta under capped secondary scope MUST NOT say main stat is capped; pre-existing overflow only reports NEW waste.
            var debuffCrit = new BuildOfferCandidateSpec
            {
                CandidateId = "Neg_Crit",
                StaticModifiers = new List<BuildStatModifierSpec>
                {
                    new() { StatId = "Crit", ModKind = BuildStatModKind.Flat, Value = -0.10, Order = 100 }
                }
            };
            var repNeg = BuildAdviceEvaluator.EvaluateCandidate(snap, debuffCrit);
            Assert.That(repNeg.PrimaryEntry.Headline, Does.Not.Contain("主体该属性也已达上限"));
            Assert.That(repNeg.PrimaryEntry.Headline, Does.Contain("降低"));

            var preOver = new BuildOfferCandidateSpec
            {
                CandidateId = "Over_1",
                StaticModifiers = new List<BuildStatModifierSpec>
                {
                    new() { StatId = "OverCap", ModKind = BuildStatModKind.Flat, Value = 0.10, Order = 100 }
                }
            };
            var repOver = BuildAdviceEvaluator.EvaluateCandidate(snap, preOver);
            Assert.That(repOver.PrimaryEntry.Headline, Does.Contain("新增溢出 0.1"));

            // I17: Empty modifier list preserves negative baseValue unclamped, matching Stat.cs
            Assert.That(BuildAdviceEvaluator.EvaluateOrderedStat(-2.0, System.Array.Empty<BuildStatModifierSpec>(), allowNegative: false), Is.EqualTo(-2.0).Within(1e-9));
        }
    }
}
