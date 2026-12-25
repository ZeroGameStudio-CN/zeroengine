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
    }
}
