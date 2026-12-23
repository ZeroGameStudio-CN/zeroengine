using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Editor;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests.MultiPart
{
    public class MultiPartEditorInspectorTests
    {
        [Test]
        public void RosterCatalogAndWeaponPolicyWarning_WorkWithoutOdin()
        {
            var roster = ScriptableObject.CreateInstance<MultiPartRosterConfig>();
            try
            {
                roster.Configure(
                    "test_boss",
                    0.5f,
                    0.7f,
                    new[]
                    {
                        new PartSlotConfig
                        {
                            SlotId = "sword_0",
                            GroupId = "swords",
                            Role = PartRole.Weapon,
                            AttackSourcePolicy = PartAttackSourcePolicy.Part,
                            InitialAnchorId = "init_s0",
                            HomeAnchorId = "home_s0",
                            RoleAnchors = new List<PartAnchorBindingConfig>
                            {
                                new() { RoleKey = "aim", AnchorId = "aim_s0" }
                            }
                        },
                        new PartSlotConfig
                        {
                            SlotId = "hand_l",
                            GroupId = "hands",
                            Role = PartRole.Destructible,
                            AttackSourcePolicy = PartAttackSourcePolicy.Owner,
                            HomeAnchorId = "home_hl"
                        }
                    },
                    System.Array.Empty<PartInterruptRuleConfig>());

                var issues = MultiPartConfigValidator.ValidateRoster(roster);
                Assert.IsTrue(issues.Exists(i => i.Code == "WEAPON_EXPLICIT_PART_SOURCE" && i.Severity == MultiPartValidationSeverity.Warning));

                var slots = new List<string>();
                var groups = new List<string>();
                var anchors = new List<string>();
                MultiPartRosterConfigEditor.CollectCatalog(roster, slots, groups, anchors);

                CollectionAssert.AreEqual(new[] { "hand_l", "sword_0" }, slots);
                CollectionAssert.AreEqual(new[] { "hands", "swords" }, groups);
                CollectionAssert.AreEqual(new[] { "aim_s0", "home_hl", "home_s0", "init_s0" }, anchors);

                var step = new ChoreographyStepConfig
                {
                    StepKind = ChoreographyStepKind.FireBeams,
                    ParallelWithPrevious = true,
                    TargetMode = PartTargetMode.ExplicitSlots,
                    TargetSlots = new List<string> { "sword_0" },
                    BeamProfileKey = "cross_laser",
                    AnticipationDuration = 0.5f,
                    BeamDuration = 2.0f
                };
                string summary = PartChoreographyAssetEditor.FormatStepSummary(step);
                StringAssert.Contains("[||]", summary);
                StringAssert.Contains("FireBeams", summary);
                StringAssert.Contains("cross_laser", summary);
            }
            finally
            {
                Object.DestroyImmediate(roster);
            }
        }
    }
}
