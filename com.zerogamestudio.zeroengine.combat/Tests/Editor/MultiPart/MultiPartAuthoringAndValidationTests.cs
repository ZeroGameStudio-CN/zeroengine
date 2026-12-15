using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Editor;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests.MultiPart
{
    public sealed class MultiPartAuthoringAndValidationTests
    {
        private readonly List<Object> createdAssets = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = createdAssets.Count - 1; i >= 0; i--)
            {
                if (createdAssets[i]) Object.DestroyImmediate(createdAssets[i]);
            }
            createdAssets.Clear();
        }

        private T CreateAsset<T>() where T : ScriptableObject
        {
            var asset = ScriptableObject.CreateInstance<T>();
            createdAssets.Add(asset);
            return asset;
        }

        [Test]
        public void SecondUnrelatedMultiPartBoss_SpiderTank4Turrets2Shields_RunsWithZeroCustomCSharp()
        {
            var rosterAsset = CreateAsset<MultiPartRosterConfig>();
            rosterAsset.Configure(
                "spider_tank_boss",
                0.4f,
                0.6f,
                new[]
                {
                    new PartSlotConfig { SlotId = "hull", GroupId = "core", Role = PartRole.Core, InitialAnchorId = "spawn", HomeAnchorId = "center" },
                    new PartSlotConfig
                    {
                        SlotId = "shield_front", GroupId = "shields", Role = PartRole.Destructible, DirectionSign = +1,
                        RoleAnchors = new List<PartAnchorBindingConfig> { new() { RoleKey = "deploy", AnchorId = "front_deploy" } }
                    },
                    new PartSlotConfig
                    {
                        SlotId = "shield_back", GroupId = "shields", Role = PartRole.Destructible, DirectionSign = -1,
                        RoleAnchors = new List<PartAnchorBindingConfig> { new() { RoleKey = "deploy", AnchorId = "back_deploy" } }
                    },
                    new PartSlotConfig { SlotId = "turret_nw", GroupId = "turrets", Role = PartRole.Weapon },
                    new PartSlotConfig { SlotId = "turret_ne", GroupId = "turrets", Role = PartRole.Weapon },
                    new PartSlotConfig { SlotId = "turret_sw", GroupId = "turrets", Role = PartRole.Weapon },
                    new PartSlotConfig { SlotId = "turret_se", GroupId = "turrets", Role = PartRole.Weapon },
                },
                new[]
                {
                    new PartInterruptRuleConfig
                    {
                        RuleId = "shields_down",
                        TargetStateKey = "OverloadVulnerable",
                        Priority = 10,
                        ActivePhases = new List<int> { 0 },
                        Condition = new PartConditionConfig
                        {
                            AnyOfGroups = new List<PartConditionGroupConfig>
                            {
                                new()
                                {
                                    AllClauses = new List<PartConditionClauseConfig>
                                    {
                                        new() { Kind = PartConditionKind.GroupAliveCount, TargetKey = "shields", Comparison = PartComparisonOp.Equal, Value = 0f }
                                    }
                                }
                            }
                        }
                    }
                });

            var choreoAsset = CreateAsset<PartChoreographyAsset>();
            choreoAsset.Configure(
                "spider_quad_sweep",
                true,
                true,
                true,
                null,
                new[]
                {
                    new ChoreographyVariantConfig
                    {
                        VariantId = "quad_sweep",
                        Weight = 1f,
                        Steps = new List<ChoreographyStepConfig>
                        {
                            new()
                            {
                                StepKind = ChoreographyStepKind.SelectPart,
                                TargetGroupId = "shields",
                                SelectionMode = PartSelectionMode.AliveRandom
                            },
                            new()
                            {
                                StepKind = ChoreographyStepKind.MoveParts,
                                TargetMode = PartTargetMode.SelectedPart,
                                AnchorMode = PartAnchorMode.SelectedPartRoleAnchor,
                                AnchorRoleKey = "deploy",
                                Duration = 0.5f,
                                WaitForCompletion = true
                            },
                            new()
                            {
                                StepKind = ChoreographyStepKind.FireBeams,
                                TargetMode = PartTargetMode.Group,
                                TargetGroupId = "turrets",
                                BeamProfileKey = "plasma_twin",
                                AnticipationDuration = 0.4f,
                                BeamDuration = 1.5f,
                                FollowPartRotation = true,
                                WaitForCompletion = true
                            }
                        }
                    }
                });

            var rosterIssues = MultiPartConfigValidator.ValidateRoster(rosterAsset);
            var choreoIssues = MultiPartConfigValidator.ValidateChoreography(choreoAsset, rosterAsset);
            Assert.That(rosterIssues, Is.Empty);
            Assert.That(choreoIssues, Is.Empty);

            var runtime = new PartRosterRuntime(rosterAsset.BuildDefinition());
            runtime.BeginEncounter(1);
            Assert.That(runtime.GetGroupAliveCount("turrets"), Is.EqualTo(4));
            runtime.ReportPartHealth("shield_front", 0f, 200f);
            runtime.ReportPartHealth("shield_back", 0f, 200f);
            Assert.That(runtime.TryEvaluateInterrupts(0, 500f, 1000f, true, out var matched), Is.True);
            Assert.That(matched.TargetStateKey, Is.EqualTo("OverloadVulnerable"));
        }

        [Test]
        public void Validator_CatchesDuplicateSlotsUnknownGroupsAndInvalidDurations()
        {
            var rosterAsset = CreateAsset<MultiPartRosterConfig>();
            rosterAsset.Configure(
                "broken_roster",
                0.5f,
                0.7f,
                new[]
                {
                    new PartSlotConfig { SlotId = "dup", GroupId = "g1" },
                    new PartSlotConfig { SlotId = "dup", GroupId = "g1" }
                },
                null);

            var choreoAsset = CreateAsset<PartChoreographyAsset>();
            choreoAsset.Configure(
                "broken_choreo",
                true,
                true,
                true,
                null,
                new[]
                {
                    new ChoreographyVariantConfig
                    {
                        VariantId = "bad",
                        Weight = 1f,
                        Steps = new List<ChoreographyStepConfig>
                        {
                            new()
                            {
                                StepKind = ChoreographyStepKind.MoveParts,
                                TargetMode = PartTargetMode.Group,
                                TargetGroupId = "nonexistent_group",
                                Duration = -1f
                            }
                        }
                    }
                });

            var rosterIssues = MultiPartConfigValidator.ValidateRoster(rosterAsset);
            var choreoIssues = MultiPartConfigValidator.ValidateChoreography(choreoAsset, rosterAsset);

            Assert.That(rosterIssues.Exists(i => i.Code == "PART_DUPLICATE_ID"), Is.True);
            Assert.That(choreoIssues.Exists(i => i.Code == "STEP_UNKNOWN_GROUP"), Is.True);
            Assert.That(choreoIssues.Exists(i => i.Code == "STEP_NEGATIVE_DURATION"), Is.True);
        }
    }
}
