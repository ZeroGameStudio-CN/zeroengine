using NUnit.Framework;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests.MultiPart
{
    public class PartMotionKernelTests
    {
        [Test]
        public void IndependentMoveAndRotateChannels_CancelMovePreservesRotation()
        {
            var kernel = new PartMotionKernel();
            kernel.BeginEncounter(2u);

            uint moveId = kernel.StartMove("sword_0", CombatVector3.Zero, new CombatVector3(10f, 0f, 0f), 0d, 1f, PartCoordinateSpace.Local, PartMotionEasing.Linear);
            uint rotId = kernel.StartRotate2D("sword_0", 0f, 180f, 0d, 2f, PartCoordinateSpace.Local, additive: true, PartMotionEasing.Linear);

            Assert.IsTrue(kernel.IsMoveActive("sword_0", moveId));
            Assert.IsTrue(kernel.IsRotateActive("sword_0", rotId));

            var mid = kernel.EvaluateSlotAtTime("sword_0", 0.5d, consumeCompleted: false);
            Assert.IsTrue(mid.HasMoveUpdate);
            Assert.AreEqual(5f, mid.Position.X, 1e-4f);
            Assert.IsTrue(mid.HasRotateUpdate);
            Assert.AreEqual(45f, mid.RotationZ, 1e-4f);

            kernel.CancelMove("sword_0", moveId);
            Assert.IsFalse(kernel.IsMoveActive("sword_0"));
            Assert.IsTrue(kernel.IsRotateActive("sword_0", rotId));

            var end = kernel.EvaluateSlotAtTime("sword_0", 2.0d, consumeCompleted: true);
            Assert.IsFalse(end.HasMoveUpdate);
            Assert.IsTrue(end.HasRotateUpdate);
            Assert.IsTrue(end.RotateCompleted);
            Assert.AreEqual(180f, end.RotationZ, 1e-4f);
            Assert.AreEqual(0, kernel.ActiveTrackCount);
        }

        [Test]
        public void ShortestAngleVsAdditiveRotation_MatchesSemantics()
        {
            var kernel = new PartMotionKernel();
            // Shortest angle from 350 -> 10 goes +20 deg (through 360/0)
            kernel.StartRotate2D("arm", 350f, 10f, 0d, 1f, PartCoordinateSpace.Local, additive: false);
            var mid = kernel.EvaluateSlotAtTime("arm", 0.5d, consumeCompleted: false);
            Assert.AreEqual(360f, mid.RotationZ, 1e-3f);

            // Additive 360 spins full circle
            kernel.StartRotate2D("sword", 30f, 360f, 0d, 1f, PartCoordinateSpace.Local, additive: true);
            var spinMid = kernel.EvaluateSlotAtTime("sword", 0.5d, consumeCompleted: false);
            Assert.AreEqual(210f, spinMid.RotationZ, 1e-3f);
        }

        [Test]
        public void LookAheadAndRigSnapshot_DeterministicAndWireFriendly()
        {
            var kernel = new PartMotionKernel();
            kernel.BeginEncounter(5u);

            uint id = kernel.StartMove("sword_1", new CombatVector3(0f, 0f, 0f), new CombatVector3(10f, 0f, 0f), 1.0d, 1.0f, PartCoordinateSpace.World, PartMotionEasing.InSine);
            Assert.IsTrue(kernel.TrySampleMoveLookAhead("sword_1", id, 1.25d, 0.5f, out var nowPos, out var futurePos, out float remaining));
            Assert.AreEqual(0.75f, remaining, 1e-4f);
            Assert.Greater(futurePos.X, nowPos.X);

            var slots = new[]
            {
                new PartSlotSpec("sword_1", "swords", PartRole.Weapon),
                new PartSlotSpec("hand_l", "hands", PartRole.Destructible, "", "", 1, null, PartAttackSourcePolicy.Part)
            };

            Assert.AreEqual(PartAttackSourcePolicy.Owner, slots[0].ResolveEffectiveAttackSourcePolicy());
            Assert.AreEqual(PartAttackSourcePolicy.Part, slots[1].ResolveEffectiveAttackSourcePolicy());

            var owner = new CombatActorLifetime(new CombatActorId(777ul), 2u);
            var snap = kernel.CaptureSnapshot(3u, owner, 120u, slots, slotId => (1u, true, true, PartPose.Create2D(nowPos, 45f)));
            Assert.IsTrue(snap.IsValid);
            Assert.AreEqual(2, snap.Parts.Length);
            Assert.AreEqual("sword_1", snap.Parts[0].SlotId);
            Assert.AreEqual(id, snap.Parts[0].MoveSegment.MotionId);
            Assert.AreEqual(5u, snap.EncounterGeneration);
        }

        [Test]
        public void ExactTickCompletion_AtTick17_AndPreviewSamplingDoesNotMutateActiveState()
        {
            var kernel = new PartMotionKernel();
            uint id = kernel.StartMove(
                "sword_0",
                CombatVector3.Zero,
                new CombatVector3(10f, 0f, 0f),
                startTimeSeconds: 0d,
                durationSeconds: 0.34f,
                PartCoordinateSpace.Local,
                PartMotionEasing.Linear,
                startTick: 0u,
                durationTicks: 17u);

            // Preview at tick 17 (consumeCompleted=false) MUST NOT mark the active motion completed.
            var preview = kernel.EvaluateSlotAtTick("sword_0", 17u, 0.02f, consumeCompleted: false);
            Assert.IsTrue(preview.MoveCompleted);
            Assert.AreEqual(10f, preview.Position.X, 1e-4f);
            Assert.IsTrue(kernel.IsMoveActive("sword_0", id), "Preview sampling must not prematurely finish the track.");

            // Authoritative tick 17 completes cleanly with zero float-rounding miss.
            var finalSample = kernel.EvaluateSlotAtTick("sword_0", 17u, 0.02f, consumeCompleted: true);
            Assert.IsTrue(finalSample.MoveCompleted);
            Assert.AreEqual(10f, finalSample.Position.X, 1e-4f);
            Assert.IsFalse(kernel.IsMoveActive("sword_0", id));

            // Tick-only track (durationSeconds=0, durationTicks=33554432) stays active on creation and
            // does NOT prematurely complete at tick 33554431 despite float(33554431/33554432)==1f (#11).
            uint bigTickId = kernel.StartMove(
                "sword_big",
                CombatVector3.Zero,
                new CombatVector3(10f, 0f, 0f),
                startTimeSeconds: 0d,
                durationSeconds: 0f,
                PartCoordinateSpace.Local,
                PartMotionEasing.Linear,
                startTick: 0u,
                durationTicks: 33554432u);
            Assert.IsTrue(kernel.IsMoveActive("sword_big", bigTickId));
            var beforeEnd = kernel.EvaluateSlotAtTick("sword_big", 33554431u, 0.02f, consumeCompleted: true);
            Assert.IsFalse(beforeEnd.MoveCompleted, "Integer tick completion must not round up prematurely.");
            Assert.IsTrue(kernel.IsMoveActive("sword_big", bigTickId));
            var exactEnd = kernel.EvaluateSlotAtTick("sword_big", 33554432u, 0.02f, consumeCompleted: true);
            Assert.IsTrue(exactEnd.MoveCompleted);
            Assert.IsFalse(kernel.IsMoveActive("sword_big", bigTickId));
        }

        [Test]
        public void ScheduledFutureMove_LookAheadUsesAbsoluteSampleTime()
        {
            var kernel = new PartMotionKernel();
            uint motionId = kernel.StartMove(
                "sword_future",
                CombatVector3.Zero,
                new CombatVector3(10f, 0f, 0f),
                startTimeSeconds: 10d,
                durationSeconds: 1f,
                PartCoordinateSpace.World,
                PartMotionEasing.Linear);

            // At t=9.0 with lookAhead=0.5 -> sample time 9.5 < start(10.0), so both current & lookAhead must be 0%.
            Assert.IsTrue(kernel.TrySampleMoveLookAhead("sword_future", motionId, 9d, 0.5f, out var pNow, out var pFuture, out float rem));
            Assert.AreEqual(0f, pNow.X, 1e-4f);
            Assert.AreEqual(0f, pFuture.X, 1e-4f);
            Assert.AreEqual(2f, rem, 1e-4f);

            // At t=9.8 with lookAhead=0.5 -> sample time 10.3 => 30% progress, matching EvaluateSlotAtTime(10.3).
            Assert.IsTrue(kernel.TrySampleMoveLookAhead("sword_future", motionId, 9.8d, 0.5f, out pNow, out pFuture, out rem));
            var actualAt103 = kernel.EvaluateSlotAtTime("sword_future", 10.3d, consumeCompleted: false);
            Assert.AreEqual(0f, pNow.X, 1e-4f);
            Assert.AreEqual(actualAt103.Position.X, pFuture.X, 1e-4f);
            Assert.AreEqual(3f, pFuture.X, 1e-4f);
            Assert.AreEqual(1.2f, rem, 1e-4f);

            // Active interval t=10.2 with lookAhead=0.5 -> 20% and 70%.
            Assert.IsTrue(kernel.TrySampleMoveLookAhead("sword_future", motionId, 10.2d, 0.5f, out pNow, out pFuture, out rem));
            Assert.AreEqual(2f, pNow.X, 1e-4f);
            Assert.AreEqual(7f, pFuture.X, 1e-4f);
            Assert.AreEqual(0.8f, rem, 1e-4f);
        }
    }
}
