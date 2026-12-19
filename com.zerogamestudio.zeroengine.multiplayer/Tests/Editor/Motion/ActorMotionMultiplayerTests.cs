using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Motion;

namespace ZeroEngine.Multiplayer.Tests.Motion
{
    [TestFixture]
    public sealed class ActorMotionMultiplayerTests
    {
        [Test]
        public void MotionPrediction3D_FlightAndParabola_AreDeterministicAcrossFractionalSamples()
        {
            var flightSnap = new MotionSnapshot3D
            {
                Kind = MotionKind.Flight,
                SampleTime = 0d,
                Features = FlightFeatures.Gravity,
                Position = MotionVector3.Zero,
                Velocity = new MotionVector3(10f, 0f, 5f),
                Forward = new MotionVector3(10f, 0f, 5f).Normalized,
                StepSeconds = 0.02f,
                PhysicsScale = 1f,
                DomainScale = 1f,
                VelocityScale = 1f,
                Acceleration = new MotionVector3(0f, -10f, 0f),
                GravityActive = true
            };
            Assert.That(flightSnap.IsValid, Is.True);

            var predictorA = new MotionPrediction3D(flightSnap);
            var predictorB = new MotionPrediction3D(flightSnap);
            var poseA = predictorA.Sample(0.25f);
            predictorB.Sample(0.10f);
            var poseB = predictorB.Sample(0.25f);
            Assert.That(poseA.Position.X, Is.EqualTo(poseB.Position.X).Within(1e-4f));
            Assert.That(poseA.Position.Y, Is.EqualTo(poseB.Position.Y).Within(1e-4f));
            Assert.That(poseA.Position.Z, Is.EqualTo(poseB.Position.Z).Within(1e-4f));
            Assert.That(poseA.Position.Z, Is.GreaterThan(1f));

            var parabolaSnap = new MotionSnapshot3D
            {
                Kind = MotionKind.Parabola,
                StepSeconds = 0.02f,
                PhysicsScale = 1f,
                DomainScale = 1f,
                VelocityScale = 1f,
                ParabolaStart = MotionVector3.Zero,
                ParabolaEnd = new MotionVector3(0f, 0f, 10f),
                ParabolaDuration = 1f,
                ParabolaHeight = 4f
            };
            Assert.That(parabolaSnap.IsValid, Is.True);
            var parabola = new MotionPrediction3D(parabolaSnap);
            var apex = parabola.Sample(0.5f);
            Assert.That(apex.Position.Y, Is.EqualTo(4f).Within(1e-4f));
            Assert.That(apex.Position.Z, Is.EqualTo(5f).Within(1e-4f));
            Assert.That(parabola.Sample(1f).AtEndpoint, Is.True);
        }

        [Test]
        public void InputRingBuffer_RecordsWrapsPrunesAndReplaysAfterAck()
        {
            var ring = new InputRingBuffer<int>(capacity: 4);
            ring.Record(1u, 101);
            ring.Record(2u, 102);
            ring.Record(3u, 103);
            ring.Record(4u, 104);
            ring.Record(5u, 105); // overwrites slot of seq 1

            Assert.That(ring.TryGet(1u, out _), Is.False);
            Assert.That(ring.TryGet(5u, out int v5), Is.True);
            Assert.That(v5, Is.EqualTo(105));

            // Stale write must NOT overwrite newer unacked input at same ring slot (1 % 4 == 5 % 4).
            ring.Record(1u, 999);
            Assert.That(ring.TryGet(5u, out int v5Still), Is.True);
            Assert.That(v5Still, Is.EqualTo(105));

            var replay = new List<int>();
            int copied = ring.CopyAfter(2u, replay);
            Assert.That(copied, Is.EqualTo(3));
            Assert.That(replay, Is.EqualTo(new[] { 103, 104, 105 }));

            int pruned = ring.PruneUpTo(3u);
            Assert.That(pruned, Is.EqualTo(2)); // seq 2 and 3
            Assert.That(ring.Count, Is.EqualTo(2));

            // Wraparound across uint.MaxValue -> 1u preserves ordering & replay
            ring.Clear();
            ring.Record(uint.MaxValue - 1u, 10);
            ring.Record(uint.MaxValue, 20);
            ring.Record(1u, 30);
            Assert.That(ring.LatestSequence, Is.EqualTo(1u));
            Assert.That(ring.CopyAfter(uint.MaxValue - 1u, replay), Is.EqualTo(2));
            Assert.That(replay, Is.EqualTo(new[] { 20, 30 }));
            Assert.That(ring.PruneUpTo(uint.MaxValue), Is.EqualTo(2));
            Assert.That(ring.Count, Is.EqualTo(1));
        }

        [Test]
        public void StateProjectionBuffer_InterpolatesCapsExtrapolationAndResetsOnEpoch()
        {
            var buffer = new StateProjectionBuffer(maxSamples: 8, interpolationDelaySeconds: 0.1f, maxExtrapolationSeconds: 0.15f);
            buffer.Push(new StateProjectionSample
            {
                ServerTime = 1.0d, Epoch = 1u,
                Position = new MotionVector3(0f, 0f, 0f),
                Velocity = new MotionVector3(10f, 0f, 0f),
                Forward = MotionVector3.Forward
            });
            buffer.Push(new StateProjectionSample
            {
                ServerTime = 1.2d, Epoch = 1u,
                Position = new MotionVector3(2f, 0f, 0f),
                Velocity = new MotionVector3(10f, 0f, 0f),
                Forward = MotionVector3.Forward
            });

            // renderServerTime 1.2 - delay 0.1 = 1.1 -> exact midpoint X=1.0
            Assert.That(buffer.TrySample(1.2d, out var mid, out bool extMid), Is.True);
            Assert.That(extMid, Is.False);
            Assert.That(mid.Position.X, Is.EqualTo(1f).Within(1e-4f));

            // Extrapolation capped at 0.15s -> X = 2.0 + 10 * 0.15 = 3.5 even when renderServerTime is far ahead
            Assert.That(buffer.TrySample(5.0d, out var cap, out bool extCap), Is.True);
            Assert.That(extCap, Is.True);
            Assert.That(cap.Position.X, Is.EqualTo(3.5f).Within(1e-4f));

            // Epoch advance clears older history and rejects older epochs
            buffer.Push(new StateProjectionSample
            {
                ServerTime = 2.0d, Epoch = 2u,
                Position = new MotionVector3(50f, 0f, 0f),
                Velocity = MotionVector3.Zero,
                Forward = MotionVector3.Forward
            });
            buffer.Push(new StateProjectionSample
            {
                ServerTime = 2.5d, Epoch = 1u, // stale epoch ignored
                Position = new MotionVector3(-99f, 0f, 0f),
                Velocity = MotionVector3.Zero,
                Forward = MotionVector3.Forward
            });
            Assert.That(buffer.Count, Is.EqualTo(1));
            Assert.That(buffer.CurrentEpoch, Is.EqualTo(2u));
        }

        [Test]
        public void ActorMotionReconciler_DistinguishesIgnoreSoftAndHardSnap()
        {
            var thresholds = ActorReconcileThresholds.Default;

            var none = ActorMotionReconciler.Evaluate(10u,
                new MotionVector3(1f, 0f, 0f), MotionVector3.Zero,
                new MotionVector3(1.01f, 0f, 0f), MotionVector3.Zero, false, in thresholds);
            Assert.That(none.Kind, Is.EqualTo(ActorReconcileKind.None));
            Assert.That(none.RequiresReplay, Is.False);

            var soft = ActorMotionReconciler.Evaluate(10u,
                new MotionVector3(1f, 0f, 0f), MotionVector3.Zero,
                new MotionVector3(1.4f, 0f, 0f), MotionVector3.Zero, false, in thresholds);
            Assert.That(soft.Kind, Is.EqualTo(ActorReconcileKind.SoftSmooth));
            Assert.That(soft.ReplayFromSequence, Is.EqualTo(11u));

            var hard = ActorMotionReconciler.Evaluate(10u,
                new MotionVector3(1f, 0f, 0f), MotionVector3.Zero,
                new MotionVector3(5f, 0f, 0f), MotionVector3.Zero, false, in thresholds);
            Assert.That(hard.Kind, Is.EqualTo(ActorReconcileKind.HardSnap));

            var epochSnap = ActorMotionReconciler.Evaluate(10u,
                new MotionVector3(1f, 0f, 0f), MotionVector3.Zero,
                new MotionVector3(1.01f, 0f, 0f), MotionVector3.Zero, epochChanged: true, in thresholds);
            Assert.That(epochSnap.Kind, Is.EqualTo(ActorReconcileKind.HardSnap));
        }
    }
}
