using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests.MultiPart
{
    public sealed class ChoreographyRunnerTests
    {
        private sealed class FakeChoreographyHost : IChoreographyHost
        {
            public float OwnerHealth { get; set; } = 1000f;
            public float OwnerMaxHealth { get; set; } = 1000f;
            public float DefaultMoveDuration => 0.5f;
            public float DefaultThrustDuration => 0.7f;

            public readonly List<string> Events = new();
            public readonly List<CombatCue> Cues = new();
            public readonly HashSet<int> ActiveThrusts = new();
            public readonly HashSet<int> ActiveBeams = new();
            public readonly HashSet<int> CompletedThrusts = new();
            public int StopAllCount;
            private int nextHandle = 1;

            public void ResetEncounter(bool resetPhaseToZero) => Events.Add($"ResetEncounter:{resetPhaseToZero}");
            public void ResetPartToAnchor(string partSlotId, string anchorId) => Events.Add($"ResetPart:{partSlotId}->{anchorId}");

            public float StartMovePart(string partSlotId, string anchorId, float duration, bool resetRotation)
            {
                Events.Add($"Move:{partSlotId}->{anchorId}:{duration:F2}:{resetRotation}");
                return duration;
            }

            public void StartRotatePart(string partSlotId, float angleDegrees, float duration)
            {
                Events.Add($"Rotate:{partSlotId}:{angleDegrees:F1}:{duration:F2}");
            }

            public void UpdatePartAim(string partSlotId, float angleOffsetDegrees)
            {
                Events.Add($"Aim:{partSlotId}");
            }

            public int StartThrustPart(string partSlotId, string anchorIdOrEmptyForTarget, float duration)
            {
                int handle = nextHandle++;
                ActiveThrusts.Add(handle);
                Events.Add($"ThrustStart:{partSlotId}->{(string.IsNullOrEmpty(anchorIdOrEmptyForTarget) ? "TARGET" : anchorIdOrEmptyForTarget)}");
                return handle;
            }

            public bool IsThrustCompleted(int thrustHandle) => CompletedThrusts.Contains(thrustHandle);

            public void FinishThrust(int thrustHandle)
            {
                if (ActiveThrusts.Remove(thrustHandle))
                    Events.Add($"ThrustFinish:{thrustHandle}");
            }

            public int StartBeam(in BeamFireRequest request)
            {
                int handle = nextHandle++;
                ActiveBeams.Add(handle);
                Events.Add($"BeamStart:{request.PartSlotId}:{request.BeamProfileKey}:{request.AnticipationDuration:F2}:{request.TotalDuration:F2}:{request.FollowPartRotation}");
                return handle;
            }

            public void StopBeam(int beamHandle)
            {
                if (ActiveBeams.Remove(beamHandle))
                    Events.Add($"BeamStop:{beamHandle}");
            }

            public void ExecuteAction(in ChoreographyActionRequest request)
            {
                string anchors = request.ResolvedAnchorIds != null ? string.Join(",", request.ResolvedAnchorIds) : string.Empty;
                Events.Add($"Action:{request.ActionKey}:{request.StringParam}:{request.FloatParam:F2}@{anchors}");
            }

            public void EmitCue(in CombatCue cue) => Cues.Add(cue);
            public void StopAllActivePresentation() => StopAllCount++;
        }

        [Test]
        public void ParallelMoveRotate_ThenAllBeams_AutoStopsAndCompletesCleanly()
        {
            var roster = new PartRosterRuntime(new PartRosterDefinition("r", new[]
            {
                new PartSlotSpec("w1", "weapons", PartRole.Weapon),
                new PartSlotSpec("w2", "weapons", PartRole.Weapon),
                new PartSlotSpec("w3", "weapons", PartRole.Weapon),
            }));
            roster.BeginEncounter(7);

            var def = new ChoreographyDefinition("triple_beam", new[]
            {
                new ChoreographyVariantSpec("main", 1f, new[]
                {
                    new ChoreographyStepSpec { StepKind = ChoreographyStepKind.Wait, Duration = 0.3f },
                    new ChoreographyStepSpec
                    {
                        StepKind = ChoreographyStepKind.MoveParts,
                        TargetMode = PartTargetMode.Group,
                        TargetGroupId = "weapons",
                        AnchorMode = PartAnchorMode.ShuffleAcrossAnchors,
                        AnchorIds = new[] { "a_l", "a_m", "a_r" },
                        Duration = 0.5f,
                        WaitForCompletion = true
                    },
                    new ChoreographyStepSpec
                    {
                        StepKind = ChoreographyStepKind.RotateParts,
                        ParallelWithPrevious = true,
                        TargetMode = PartTargetMode.Group,
                        TargetGroupId = "weapons",
                        AngleDegrees = 180f,
                        Duration = 1.0f,
                        WaitForCompletion = true
                    },
                    new ChoreographyStepSpec
                    {
                        StepKind = ChoreographyStepKind.FireBeams,
                        TargetMode = PartTargetMode.Group,
                        TargetGroupId = "weapons",
                        BeamProfileKey = "cross_laser",
                        AnticipationDuration = 0.5f,
                        BeamDuration = 1.2f,
                        WaitForCompletion = true
                    },
                    new ChoreographyStepSpec { StepKind = ChoreographyStepKind.Wait, Duration = 0.5f }
                })
            });

            var host = new FakeChoreographyHost();
            var runner = new ChoreographyRunner();
            runner.Start(def, roster, host, new SystemMultiPartRandom(1), generation: 7, now: 10.0);

            Assert.That(runner.IsRunning, Is.True);
            Assert.That(host.Events, Is.Empty);

            // After 0.3s wait -> Move + Rotate start together; waits for max(0.5, 1.0) = 1.0s
            runner.Tick(10.31);
            Assert.That(host.Events.FindAll(e => e.StartsWith("Move:")).Count, Is.EqualTo(3));
            Assert.That(host.Events.FindAll(e => e.StartsWith("Rotate:")).Count, Is.EqualTo(3));
            Assert.That(host.ActiveBeams.Count, Is.EqualTo(0));

            // Still waiting at +0.7s (total 11.01)
            runner.Tick(11.01);
            Assert.That(host.ActiveBeams.Count, Is.EqualTo(0));

            // At 11.32 -> beams fire
            runner.Tick(11.32);
            Assert.That(host.ActiveBeams.Count, Is.EqualTo(3));
            Assert.That(host.Cues.FindAll(c => c.CueId == "Beam.Anticipate" && c.Generation == 7).Count, Is.EqualTo(3));

            // At 12.53 -> beams auto-stop and final 0.5s wait starts
            runner.Tick(12.53);
            Assert.That(host.ActiveBeams.Count, Is.EqualTo(0));
            Assert.That(runner.IsCompleted, Is.False);

            // At 13.04 -> completes
            runner.Tick(13.04);
            Assert.That(runner.IsCompleted, Is.True);
            Assert.That(host.Cues.FindAll(c => c.CueId == "Beam.End" && c.Generation == 7).Count, Is.EqualTo(3));
        }

        [Test]
        public void CancelMidBarrage_ImmediatelyStopsAllBeamsAndIgnoresLateTicks()
        {
            var roster = new PartRosterRuntime(new PartRosterDefinition("r", new[]
            {
                new PartSlotSpec("w1", "weapons", PartRole.Weapon),
                new PartSlotSpec("w2", "weapons", PartRole.Weapon),
                new PartSlotSpec("w3", "weapons", PartRole.Weapon),
            }));
            roster.BeginEncounter(3);

            var def = new ChoreographyDefinition("barrage", new[]
            {
                new ChoreographyVariantSpec("main", 1f, new[]
                {
                    new ChoreographyStepSpec
                    {
                        StepKind = ChoreographyStepKind.StaggeredBeamBarrage,
                        TargetMode = PartTargetMode.Group,
                        TargetGroupId = "weapons",
                        BarrageShotCount = 9,
                        BarrageShotInterval = 0.6f,
                        AnticipationDuration = 0.6f,
                        BeamDuration = 1.1f,
                        BarrageTotalDuration = 6.0f,
                        BarrageAimUpcoming = true,
                        BeamProfileKey = "cross_laser"
                    }
                })
            });

            var host = new FakeChoreographyHost();
            var runner = new ChoreographyRunner();
            runner.Start(def, roster, host, new SystemMultiPartRandom(9), generation: 3, now: 0.0);

            Assert.That(host.ActiveBeams.Count, Is.EqualTo(1));
            runner.Tick(0.65);
            Assert.That(host.ActiveBeams.Count, Is.EqualTo(2));
            Assert.That(host.Events.Exists(e => e.StartsWith("Aim:")), Is.True);

            runner.Cancel();
            Assert.That(runner.IsRunning, Is.False);
            Assert.That(host.ActiveBeams.Count, Is.EqualTo(0));
            Assert.That(host.StopAllCount, Is.EqualTo(1));

            int eventsAfterCancel = host.Events.Count;
            runner.Tick(2.0);
            Assert.That(host.Events.Count, Is.EqualTo(eventsAfterCancel));
        }

        [Test]
        public void BranchCompleteIf_AllowsSingleBreakEarlyExitAndDoubleBreakChain()
        {
            var roster = new PartRosterRuntime(new PartRosterDefinition("r", new[]
            {
                new PartSlotSpec("shield_l", "shields", PartRole.Destructible),
                new PartSlotSpec("shield_r", "shields", PartRole.Destructible),
            }));

            var def = new ChoreographyDefinition("break_chain", new[]
            {
                new ChoreographyVariantSpec("main", 1f, new[]
                {
                    new ChoreographyStepSpec { StepKind = ChoreographyStepKind.EmitAction, ActionKey = "Phase1Break" },
                    new ChoreographyStepSpec
                    {
                        StepKind = ChoreographyStepKind.BranchCompleteIf,
                        GuardCondition = PartConditionSpec.AllOf(
                            new PartConditionClause(PartConditionKind.GroupAliveCount, "shields", PartComparisonOp.GreaterOrEqual, 1f))
                    },
                    new ChoreographyStepSpec { StepKind = ChoreographyStepKind.EmitAction, ActionKey = "DoubleBreakChain" }
                })
            });

            // Case 1: Only one shield broken -> stops before DoubleBreakChain
            roster.BeginEncounter(1);
            roster.ReportPartHealth("shield_l", 0f, 50f);
            var host1 = new FakeChoreographyHost();
            var runner = new ChoreographyRunner();
            runner.Start(def, roster, host1, new SystemMultiPartRandom(1), 1, 0.0);
            Assert.That(runner.IsCompleted, Is.True);
            Assert.That(host1.Events, Has.Some.Contains("Phase1Break"));
            Assert.That(host1.Events, Has.None.Contains("DoubleBreakChain"));

            // Case 2: Both shields broken -> executes DoubleBreakChain
            roster.ReportPartHealth("shield_r", 0f, 50f);
            var host2 = new FakeChoreographyHost();
            runner.Start(def, roster, host2, new SystemMultiPartRandom(1), 1, 0.0);
            Assert.That(runner.IsCompleted, Is.True);
            Assert.That(host2.Events, Has.Some.Contains("Phase1Break"));
            Assert.That(host2.Events, Has.Some.Contains("DoubleBreakChain"));
        }
    }
}
