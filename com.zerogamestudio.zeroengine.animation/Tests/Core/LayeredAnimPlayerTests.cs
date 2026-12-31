using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Animation.Core;

namespace ZeroEngine.Animation.Tests.Core
{
    [TestFixture, Category("Unit")]
    public sealed class LayeredAnimPlayerTests
    {
        private const string SampleLibJson = @"{
  ""schemaVersion"": 1,
  ""libraryId"": ""hero.sample"",
  ""atlas"": {
    ""pixelsPerUnit"": 32, ""canvasWidth"": 64, ""canvasHeight"": 64, ""footRow"": 4, ""columns"": 8, ""rows"": 8,
    ""diffuseAssetPath"": ""Assets/Art/Hero_Diffuse.png"",
    ""secondaryMaps"": [ { ""kind"": ""Normal"", ""assetPath"": ""Assets/Art/Hero_Normal.png"", ""expectedWidth"": 512, ""expectedHeight"": 512 } ]
  },
  ""clips"": [
    {
      ""clipId"": ""idle"", ""loopMode"": ""Loop"", ""directionMode"": ""Four"",
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 0, ""durationMs"": 85 }, { ""col"": 2, ""row"": 0, ""durationMs"": 215 } ] },
        { ""direction"": ""North"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 0, ""durationMs"": 85 }, { ""col"": 2, ""row"": 0, ""durationMs"": 215 } ] },
        { ""direction"": ""East"",  ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 0, ""durationMs"": 85 }, { ""col"": 2, ""row"": 0, ""durationMs"": 215 } ] },
        { ""direction"": ""West"",  ""mirrorX"": true,  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 4700 }, { ""col"": 1, ""row"": 0, ""durationMs"": 85 }, { ""col"": 2, ""row"": 0, ""durationMs"": 215 } ] }
      ]
    },
    {
      ""clipId"": ""walk"", ""loopMode"": ""Loop"", ""directionMode"": ""Four"", ""metersPerCycle"": 2.4, ""phaseCarry"": ""CarryNormalizedPhase"",
      ""markers"": [ { ""markerId"": ""footstep"", ""timeSeconds"": 0.15, ""frameIndex"": 1, ""payload"": ""left"" }, { ""markerId"": ""footstep"", ""timeSeconds"": 0.45, ""frameIndex"": 3, ""payload"": ""right"" } ],
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 1, ""durationMs"": 150 }, { ""col"": 1, ""row"": 1, ""durationMs"": 150 }, { ""col"": 2, ""row"": 1, ""durationMs"": 150 }, { ""col"": 3, ""row"": 1, ""durationMs"": 150 } ] },
        { ""direction"": ""North"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 1, ""durationMs"": 150 }, { ""col"": 1, ""row"": 1, ""durationMs"": 150 }, { ""col"": 2, ""row"": 1, ""durationMs"": 150 }, { ""col"": 3, ""row"": 1, ""durationMs"": 150 } ] },
        { ""direction"": ""East"",  ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 1, ""durationMs"": 150 }, { ""col"": 1, ""row"": 1, ""durationMs"": 150 }, { ""col"": 2, ""row"": 1, ""durationMs"": 150 }, { ""col"": 3, ""row"": 1, ""durationMs"": 150 } ] },
        { ""direction"": ""West"",  ""mirrorX"": true,  ""frames"": [ { ""col"": 0, ""row"": 1, ""durationMs"": 150 }, { ""col"": 1, ""row"": 1, ""durationMs"": 150 }, { ""col"": 2, ""row"": 1, ""durationMs"": 150 }, { ""col"": 3, ""row"": 1, ""durationMs"": 150 } ] }
      ]
    },
    {
      ""clipId"": ""run"", ""loopMode"": ""Loop"", ""directionMode"": ""Four"", ""metersPerCycle"": 3.6, ""phaseCarry"": ""CarryNormalizedPhase"",
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 2, ""durationMs"": 100 }, { ""col"": 1, ""row"": 2, ""durationMs"": 100 }, { ""col"": 2, ""row"": 2, ""durationMs"": 100 }, { ""col"": 3, ""row"": 2, ""durationMs"": 100 } ] },
        { ""direction"": ""North"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 2, ""durationMs"": 100 }, { ""col"": 1, ""row"": 2, ""durationMs"": 100 }, { ""col"": 2, ""row"": 2, ""durationMs"": 100 }, { ""col"": 3, ""row"": 2, ""durationMs"": 100 } ] },
        { ""direction"": ""East"",  ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 2, ""durationMs"": 100 }, { ""col"": 1, ""row"": 2, ""durationMs"": 100 }, { ""col"": 2, ""row"": 2, ""durationMs"": 100 }, { ""col"": 3, ""row"": 2, ""durationMs"": 100 } ] },
        { ""direction"": ""West"",  ""mirrorX"": true,  ""frames"": [ { ""col"": 0, ""row"": 2, ""durationMs"": 100 }, { ""col"": 1, ""row"": 2, ""durationMs"": 100 }, { ""col"": 2, ""row"": 2, ""durationMs"": 100 }, { ""col"": 3, ""row"": 2, ""durationMs"": 100 } ] }
      ]
    },
    {
      ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""directionMode"": ""Four"", ""isOffensive"": true,
      ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.15, ""frameIndex"": 1, ""payload"": ""slash"" } ],
      ""windows"": [ { ""windowId"": ""window.cancel"", ""startSeconds"": 0.20, ""endSeconds"": 0.35 }, { ""windowId"": ""window.hitbox"", ""startSeconds"": 0.10, ""endSeconds"": 0.22 } ],
      ""tracks"": [
        { ""direction"": ""South"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 3, ""durationMs"": 100, ""rootDeltaX"": 0.1, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 0.5, ""y"": 1.0, ""rotationDeg"": 30 } ] }, { ""col"": 1, ""row"": 3, ""durationMs"": 100, ""rootDeltaX"": 0.3, ""rootDeltaY"": 0.05, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 1.2, ""y"": 0.9, ""rotationDeg"": -15 } ] }, { ""col"": 2, ""row"": 3, ""durationMs"": 200, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 0.8, ""y"": 0.8, ""rotationDeg"": 0 } ] } ] },
        { ""direction"": ""North"", ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 3, ""durationMs"": 100 }, { ""col"": 1, ""row"": 3, ""durationMs"": 100 }, { ""col"": 2, ""row"": 3, ""durationMs"": 200 } ] },
        { ""direction"": ""East"",  ""mirrorX"": false, ""frames"": [ { ""col"": 0, ""row"": 3, ""durationMs"": 100, ""rootDeltaX"": 0.1, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 0.5, ""y"": 1.0, ""rotationDeg"": 30 } ] }, { ""col"": 1, ""row"": 3, ""durationMs"": 100 }, { ""col"": 2, ""row"": 3, ""durationMs"": 200 } ] },
        { ""direction"": ""West"",  ""mirrorX"": true,  ""frames"": [ { ""col"": 0, ""row"": 3, ""durationMs"": 100, ""rootDeltaX"": 0.1, ""sockets"": [ { ""socketId"": ""weapon.tip"", ""x"": 0.5, ""y"": 1.0, ""rotationDeg"": 30 } ] }, { ""col"": 1, ""row"": 3, ""durationMs"": 100 }, { ""col"": 2, ""row"": 3, ""durationMs"": 200 } ] }
      ]
    },
    { ""clipId"": ""attack.combo2"", ""loopMode"": ""Once"", ""directionMode"": ""Single"", ""isOffensive"": true, ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.10, ""frameIndex"": 0 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 4, ""durationMs"": 250 } ] } ] },
    { ""clipId"": ""guard.enter"", ""loopMode"": ""Once"", ""directionMode"": ""Single"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 5, ""durationMs"": 80 } ] } ] },
    { ""clipId"": ""guard.exit"",  ""loopMode"": ""Once"", ""directionMode"": ""Single"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 2, ""row"": 5, ""durationMs"": 80 } ] } ] },
    { ""clipId"": ""guard"", ""loopMode"": ""HoldLast"", ""directionMode"": ""Single"", ""enterClipId"": ""guard.enter"", ""exitClipId"": ""guard.exit"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 1, ""row"": 5, ""durationMs"": 200 } ] } ] },
    { ""clipId"": ""break"", ""loopMode"": ""Once"", ""directionMode"": ""Single"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 6, ""durationMs"": 300 } ] } ] }
  ]
}";

        private static AnimLibraryBlob BuildSample()
        {
            Assert.That(AnimLibraryJsonCodec.TryParse(SampleLibJson, out AnimLibraryBlob lib, out string err), Is.True, err);
            return lib;
        }

        [Test]
        public void NonUniformFrameDurations_AndLongSessionDoubleClock_Preserve85msBlink()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var buf = new AnimMarkerHit[8];
            for (int i = 0; i < 47; i++) player.Advance(0.1d, buf, out _);
            Assert.That(player.CurrentSample.FrameIndex, Is.EqualTo(1));
            player.Advance(0.085d, buf, out _);
            Assert.That(player.CurrentSample.FrameIndex, Is.EqualTo(2));
        }

        [Test]
        public void DistanceDrivenLocomotion_AndCarryNormalizedPhase_PreventFootSkating()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipWalk);
            var buf = new AnimMarkerHit[8];
            player.AdvanceDistance(1.2d, buf, out int mc);
            Assert.That(player.CurrentSample.NormalizedTime, Is.EqualTo(0.5d).Within(1e-6d));
            Assert.That(mc, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerFootstep));

            player.SetBaseClip(AnimKnownIds.ClipRun);
            Assert.That(player.CurrentSample.NormalizedTime, Is.EqualTo(0.5d).Within(1e-6d));
        }

        [Test]
        public void PriorityPreemption_AndReentrantPlayActionInCallback_NeverDeadlock()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var ended = new List<(AnimActionHandle h, AnimEndReason r)>();
            player.ActionEnded += (h, r) => ended.Add((h, r));

            AnimActionHandle atk = player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 30);
            Assert.That(player.PlayAction(AnimKnownIds.ClipGuard, priority: 20).IsValid, Is.False);
            AnimActionHandle brk = player.PlayAction(AnimKnownIds.ClipBreak, priority: 80);
            Assert.That(brk.IsValid, Is.True);
            Assert.That(ended, Has.Count.EqualTo(1));
            Assert.That(ended[0], Is.EqualTo((atk, AnimEndReason.Interrupted)));

            bool reentered = false;
            player.ActionEnded += (h, r) =>
            {
                if (h == brk && !reentered) { reentered = true; player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 30); }
            };
            var buf = new AnimMarkerHit[8];
            player.Advance(0.20d, buf, out _);
            player.Advance(0.20d, buf, out _);
            Assert.That(reentered, Is.True);
            Assert.That(player.HasActiveAction, Is.True);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipBasicAttack));
        }

        [Test]
        public void ThreePhaseGuard_EnterHoldExit_TransitionsDeterministically()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var ended = new List<AnimEndReason>();
            player.ActionEnded += (_, r) => ended.Add(r);
            var buf = new AnimMarkerHit[8];

            AnimActionHandle guard = player.PlayAction(AnimKnownIds.ClipGuard, priority: 20);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("guard.enter")));
            player.Advance(0.10d, buf, out _);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipGuard));
            player.Advance(0.25d, buf, out _);
            Assert.That(player.HasActiveAction, Is.True);

            Assert.That(player.RequestActionExit(guard), Is.True);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("guard.exit")));
            player.Advance(0.10d, buf, out _);
            Assert.That(player.HasActiveAction, Is.False);
            Assert.That(ended, Is.EqualTo(new[] { AnimEndReason.Completed }));
        }

        [Test]
        public void ComboCancelBuffer_FiresOnlyWhenCancelWindowOpens()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            var buf = new AnimMarkerHit[8];

            player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 30);
            AnimActionHandle combo = player.TryQueueCancelAction(AnimStableId.From("attack.combo2"), AnimKnownIds.WindowCancel, priority: 30);
            Assert.That(combo.IsValid, Is.True);

            player.Advance(0.12d, buf, out _);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipBasicAttack));
            player.Advance(0.10d, buf, out int mc);
            Assert.That(mc, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("attack.combo2")));
        }

        [Test]
        public void MirrorDirection_InvertsNormalTangentSocketXAndRootDelta()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetDirection(AnimDirection8.West);
            player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 30);
            Assert.That(player.CurrentSample.MirrorX, Is.True);
            Assert.That(player.CurrentSample.InvertNormalTangentX, Is.True);
            Assert.That(player.CurrentSample.RootDeltaX, Is.LessThan(0f));
            Assert.That(player.TryGetSocket(AnimStableId.From("weapon.tip"), out AnimSocketSample s), Is.True);
            Assert.That(s.X, Is.EqualTo(-0.5f).Within(1e-5f));
            Assert.That(s.RotationDeg, Is.EqualTo(-30f).Within(1e-5f));
        }

        [Test]
        public void SpeedLeases_ComposeMultiplicatively_SupportHitstopZero_AndExpireOnReset()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipWalk);
            using var fast = player.AcquireSpeedLease(2.0d);
            using var hitstop = player.AcquireSpeedLease(0.0d);
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(0.0d));
            hitstop.Dispose();
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(2.0d));
            player.ResetForPool();
            Assert.That(fast.IsActive, Is.False);
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(1.0d));
        }

        [Test]
        public void ExternalOverrideLease_BlocksGameplay_AndAutoReleasesWhenOwnerDead()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipIdle);
            bool alive = true;
            var lease = player.AcquireExternalOverride(() => alive);
            var buf = new AnimMarkerHit[8];
            lease.Sample(AnimKnownIds.ClipBasicAttack, AnimDirection8.South, 0.20d, true, buf, out int mc);
            Assert.That(mc, Is.EqualTo(1));
            // Reverse scrub must suppress duplicate markers
            lease.Sample(AnimKnownIds.ClipBasicAttack, AnimDirection8.South, 0.10d, true, buf, out int revMc);
            Assert.That(revMc, Is.EqualTo(0));
            alive = false;
            Assert.That(player.HasExternalOverride, Is.False);
        }

        [Test]
        public void SnapshotRoundTrip_AndMalformedDeltas_FailClosed()
        {
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipWalk);
            var buf = new AnimMarkerHit[8];
            player.Advance(double.NaN, buf, out _);
            player.Advance(-5d, buf, out _);
            player.Advance(0.18d, buf, out _);
            AnimPlaybackSnapshot snap = player.CaptureSnapshot();
            player.ResetForPool();
            player.RestoreSnapshot(in snap);
            Assert.That(player.CurrentSample.ClipId, Is.EqualTo(AnimKnownIds.ClipWalk));
            Assert.That(player.CurrentSample.ClipTimeSeconds, Is.EqualTo(0.18d).Within(1e-6d));
        }

        [Test]
        public void NeonFinalReviewRegressions_AdvanceDistanceAction_DynamicLeases_CancelMarkerCutoff_AndCurvesBoxes()
        {
            // 1) C4: AdvanceDistance(dist, fallbackDt) must NOT freeze active Action clip while moving
            var player = new LayeredAnimPlayer(BuildSample());
            player.SetBaseClip(AnimKnownIds.ClipWalk);
            player.PlayAction(AnimKnownIds.ClipBasicAttack, priority: 30);
            var buf = new AnimMarkerHit[8];
            player.AdvanceDistance(0.5d, 0.16d, buf, out int mc);
            Assert.That(mc, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));
            Assert.That(player.CurrentSample.ClipTimeSeconds, Is.EqualTo(0.16d).Within(1e-5d));

            // 2) I6: >4 concurrent speed leases must dynamically grow (5th hitstop lease NEVER silently drops!)
            var leases = new AnimSpeedLease[6];
            for (int i = 0; i < 5; i++) leases[i] = player.AcquireSpeedLease(1.0d);
            leases[5] = player.AcquireSpeedLease(0.0d);
            Assert.That(leases[5].IsActive, Is.True);
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(0.0d));
            foreach (var l in leases) l.Dispose();
            Assert.That(player.GetEffectiveSpeed(), Is.EqualTo(1.0d));

            // 3) I6: Queued cancel window must suppress post-cancel markers in the same step
            const string cancelJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.cancel.cutoff"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [
    {
      ""clipId"": ""attack.a"", ""loopMode"": ""Once"", ""directionMode"": ""Single"",
      ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.10, ""frameIndex"": 0 }, { ""markerId"": ""late.sfx"", ""timeSeconds"": 0.25, ""frameIndex"": 1 } ],
      ""windows"": [ { ""windowId"": ""window.cancel"", ""startSeconds"": 0.15, ""endSeconds"": 0.30 } ],
      ""curves"": [ { ""curveId"": ""glow"", ""keys"": [ { ""t"": 0.0, ""v"": 0.0 }, { ""t"": 0.2, ""v"": 1.0 } ] } ],
      ""tracks"": [ { ""direction"": ""South"", ""mirrorX"": true, ""frames"": [
        { ""col"": 0, ""row"": 0, ""durationMs"": 150, ""boxes"": [ { ""boxId"": ""slash"", ""kind"": ""Hitbox"", ""x"": 0.2, ""y"": 0.1, ""w"": 0.8, ""h"": 0.4 } ] },
        { ""col"": 1, ""row"": 0, ""durationMs"": 150 }
      ] } ]
    },
    { ""clipId"": ""attack.b"", ""loopMode"": ""Once"", ""directionMode"": ""Single"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(cancelJson, out AnimLibraryBlob cLib, out string cErr), Is.True, cErr);
            var cp = new LayeredAnimPlayer(cLib);
            cp.PlayAction(AnimStableId.From("attack.a"), 10);
            Assert.That(cp.EvaluateCurve(AnimStableId.From("glow")), Is.EqualTo(0f).Within(1e-5f));
            var boxes = new AnimBoxBlob[4];
            Assert.That(cp.GetCurrentFrameBoxes(boxes), Is.EqualTo(1));
            Assert.That(boxes[0].X, Is.EqualTo(-1.0f).Within(1e-5f)); // Mirrored: -(0.2 + 0.8)

            cp.TryQueueCancelAction(AnimStableId.From("attack.b"), AnimKnownIds.WindowCancel, 10);
            cp.Advance(0.28d, buf, out int cmc);
            Assert.That(cmc, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact)); // late.sfx at 0.25s suppressed!
            Assert.That(cp.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("attack.b")));

            // 4) F2: Re-entrant ActionEnded during TryQueueCancelAction must NOT corrupt returned handle
            var rp = new LayeredAnimPlayer(BuildSample());
            rp.PlayAction(AnimKnownIds.ClipBasicAttack, 10);
            AnimActionHandle q1 = rp.TryQueueCancelAction(AnimStableId.From("attack.combo2"), AnimKnownIds.WindowCancel, 10);
            rp.ActionEnded += (h, _) => { if (h == q1) rp.CancelAction(); };
            AnimActionHandle q2 = rp.TryQueueCancelAction(AnimKnownIds.ClipBreak, AnimKnownIds.WindowCancel, 10);
            Assert.That(q2.IsValid, Is.True);
            Assert.That(q2.ClipId, Is.EqualTo(AnimKnownIds.ClipBreak));

            // 5) Asymmetric multi-direction tracks: clip-level metersPerCycle advances by exact normalized cycle per track,
            //    while optional per-track metersPerCycle preserves 1:1 authored playback speed across asymmetric track lengths.
            const string asymJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.asym.dir"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [
    {
      ""clipId"": ""walk"", ""loopMode"": ""Loop"", ""directionMode"": ""Four"", ""metersPerCycle"": 2.0,
      ""tracks"": [
        { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] },
        { ""direction"": ""East"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
        { ""direction"": ""North"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
        { ""direction"": ""West"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] }
      ]
    },
    {
      ""clipId"": ""run"", ""loopMode"": ""Loop"", ""directionMode"": ""Four"", ""metersPerCycle"": 4.0,
      ""tracks"": [
        { ""direction"": ""South"", ""metersPerCycle"": 4.0, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
        { ""direction"": ""East"",  ""metersPerCycle"": 8.0, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] },
        { ""direction"": ""North"", ""metersPerCycle"": 4.0, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
        { ""direction"": ""West"",  ""metersPerCycle"": 4.0, ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] }
      ]
    }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(asymJson, out AnimLibraryBlob asymLib, out _), Is.True);
            var ap = new LayeredAnimPlayer(asymLib);
            ap.SetBaseClip(AnimKnownIds.ClipWalk);
            ap.SetDirection(AnimDirection8.East);
            ap.AdvanceDistance(1.0d, 0.25d, buf, out _);
            Assert.That(ap.CurrentSample.NormalizedTime, Is.EqualTo(0.5d).Within(1e-5d));

            ap.SetDirection(AnimDirection8.South);
            Assert.That(ap.CurrentSample.NormalizedTime, Is.EqualTo(0.5d).Within(1e-5d)); // phase preserved across asymmetric switch!

            ap.SetBaseClip(AnimKnownIds.ClipRun);
            ap.SetDirection(AnimDirection8.East);
            ap.AdvanceDistance(4.0d, 0.5d, buf, out _);
            Assert.That(ap.CurrentSample.ClipTimeSeconds, Is.EqualTo(0.5d).Within(1e-5d)); // track stride 8.0m -> 0.5s in 4.0m
        }

        [Test]
        public void DualReviewR1Regressions_Loop60HzMarker_ZeroCancelWindow_RemainingDt_MissingDir_OverrideSwap_ZeroGcDir()
        {
            var buf = new AnimMarkerHit[16];

            // I07: 60Hz (1d/60) on 500ms loop and 0.01f on 40ms loop must fire t=0 marker ONCE per cycle (no double-fire!)
            const string loop60Json = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.loop60"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [
    { ""clipId"": ""walk500"", ""loopMode"": ""Loop"", ""markers"": [ { ""markerId"": ""footstep"", ""timeSeconds"": 0.0, ""frameIndex"": 0 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] } ] },
    { ""clipId"": ""walk40"",  ""loopMode"": ""Loop"", ""markers"": [ { ""markerId"": ""footstep"", ""timeSeconds"": 0.0, ""frameIndex"": 0 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(loop60Json, out AnimLibraryBlob l60, out _), Is.True);
            var p60 = new LayeredAnimPlayer(l60);
            p60.SetBaseClip(AnimStableId.From("walk500"));
            var hits500 = new List<int>();
            for (int step = 1; step <= 90; step++)
            {
                p60.Advance(1d / 60d, buf, out int mc);
                for (int k = 0; k < mc; k++) hits500.Add(step);
            }
            Assert.That(hits500, Is.EqualTo(new[] { 1, 30, 60, 90 }));

            p60.SetBaseClip(AnimStableId.From("walk40"));
            var hits40 = new List<int>();
            for (int step = 1; step <= 12; step++)
            {
                p60.Advance((double)0.01f, buf, out int mc);
                for (int k = 0; k < mc; k++) hits40.Add(step);
            }
            Assert.That(hits40, Is.EqualTo(new[] { 1, 4, 8, 12 }));

            // I08: [0,0] loop-boundary cancel window must trigger on first wrap AND carry remaining dt across cancel transition!
            const string cancelLoopJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.cancel.loop"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [
    { ""clipId"": ""loop.zero"", ""loopMode"": ""Loop"", ""windows"": [ { ""windowId"": ""window.cancel"", ""startSeconds"": 0.0, ""endSeconds"": 0.0 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] } ] },
    { ""clipId"": ""atk.open"", ""loopMode"": ""Once"", ""windows"": [ { ""windowId"": ""window.cancel"", ""startSeconds"": 0.05, ""endSeconds"": 0.15 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200 } ] } ] },
    { ""clipId"": ""atk.next"", ""loopMode"": ""Once"", ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.06, ""frameIndex"": 0 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 250 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(cancelLoopJson, out AnimLibraryBlob clLib, out _), Is.True);
            var pCancel = new LayeredAnimPlayer(clLib);
            pCancel.PlayAction(AnimStableId.From("loop.zero"), 10);
            pCancel.Advance(0.25d, buf, out _); // now at 0.25s, past t=0
            Assert.That(pCancel.TryQueueCancelAction(AnimStableId.From("atk.next"), AnimKnownIds.WindowCancel, 10).IsValid, Is.True);
            pCancel.Advance(0.25d, buf, out _); // 0.50
            pCancel.Advance(0.25d, buf, out _); // 0.75
            pCancel.Advance(0.25d, buf, out _); // wraps to 1.0 == 0.0 -> MUST switch to atk.next!
            Assert.That(pCancel.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("atk.next")));

            // Remaining dt across cancel transition: single 200ms step must match 50ms + 150ms split!
            var pSingle = new LayeredAnimPlayer(clLib);
            pSingle.PlayAction(AnimStableId.From("atk.open"), 10);
            pSingle.TryQueueCancelAction(AnimStableId.From("atk.next"), AnimKnownIds.WindowCancel, 10);
            pSingle.Advance(0.20d, buf, out int singleMc);
            Assert.That(pSingle.CurrentSample.ClipId, Is.EqualTo(AnimStableId.From("atk.next")));
            Assert.That(pSingle.CurrentSample.ClipTimeSeconds, Is.EqualTo(0.15d).Within(1e-6d));
            Assert.That(singleMc, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));

            // I09: Unsorted markers sorted chronologically + (double)0.1f end-of-clip marker always collected
            const string orderAndFloatJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.order.float"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [
    { ""clipId"": ""atk.order"", ""loopMode"": ""Once"", ""markers"": [
      { ""markerId"": ""contact"", ""timeSeconds"": 0.16, ""frameIndex"": 0 },
      { ""markerId"": ""sfx.draw"", ""timeSeconds"": 0.08, ""frameIndex"": 0 }
    ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200 } ] } ] },
    { ""clipId"": ""atk.f01"", ""loopMode"": ""Once"", ""isOffensive"": true, ""markers"": [
      { ""markerId"": ""contact"", ""timeSeconds"": 0.10000000149011612, ""frameIndex"": 0 }
    ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(orderAndFloatJson, out AnimLibraryBlob ofLib, out string ofErr), Is.True, ofErr);
            var pOrd = new LayeredAnimPlayer(ofLib);
            pOrd.PlayAction(AnimStableId.From("atk.order"), 10);
            pOrd.Advance(0.20d, buf, out int ordMc);
            Assert.That(ordMc, Is.EqualTo(2));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimStableId.From("sfx.draw")));
            Assert.That(buf[1].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));

            pOrd.PlayAction(AnimStableId.From("atk.f01"), 10);
            pOrd.Advance(0.15d, buf, out int f01Mc);
            Assert.That(f01Mc, Is.EqualTo(1));
            Assert.That(buf[0].MarkerId, Is.EqualTo(AnimKnownIds.MarkerContact));

            // I05: Missing direction track rejected by PlayAction (and mid-action missing track ends as Interrupted, not Completed)
            const string partialDirJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.partial.dir"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""directionMode"": ""Four"", ""isOffensive"": true,
    ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.08, ""frameIndex"": 0 } ],
    ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(partialDirJson, out AnimLibraryBlob pdLib, out _), Is.True);
            var pDir = new LayeredAnimPlayer(pdLib);
            pDir.SetDirection(AnimDirection8.East);
            Assert.That(pDir.PlayAction(AnimKnownIds.ClipBasicAttack, 10).IsValid, Is.False);
            pDir.SetDirection(AnimDirection8.South);
            var reasons = new List<AnimEndReason>();
            pDir.ActionEnded += (_, r) => reasons.Add(r);
            Assert.That(pDir.PlayAction(AnimKnownIds.ClipBasicAttack, 10).IsValid, Is.True);
            pDir.SetDirection(AnimDirection8.East);
            pDir.Advance(0.05d, buf, out _);
            Assert.That(reasons, Is.EqualTo(new[] { AnimEndReason.Interrupted }));

            // I13: SetLibrary(newLib, resetState: false) must re-sample active ExternalOverride from new library
            const string libAJson = @"{ ""schemaVersion"": 1, ""libraryId"": ""lib.a"", ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 }, ""clips"": [ { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 1, ""row"": 0, ""durationMs"": 100 } ] } ] } ] }";
            const string libBJson = @"{ ""schemaVersion"": 1, ""libraryId"": ""lib.b"", ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 }, ""clips"": [ { ""clipId"": ""idle"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] } ] }";
            Assert.That(AnimLibraryJsonCodec.TryParse(libAJson, out AnimLibraryBlob libA, out _), Is.True);
            Assert.That(AnimLibraryJsonCodec.TryParse(libBJson, out AnimLibraryBlob libB, out _), Is.True);
            var pOv = new LayeredAnimPlayer(libA);
            using var ovLease = pOv.AcquireExternalOverride();
            ovLease.Sample(AnimKnownIds.ClipIdle, AnimDirection8.South, 0d);
            Assert.That(pOv.CurrentSample.CellCol, Is.EqualTo(1));
            pOv.SetLibrary(libB, resetState: false);
            Assert.That(pOv.CurrentSample.CellCol, Is.EqualTo(0));

            // M01 / Neon-I3: Zero-GC SetDirection hot path (pure .NET check; Unity Mono verified via Is.Not.AllocatingGCMemory in Editor tests)
            var pGc = new LayeredAnimPlayer(BuildSample());
            pGc.SetBaseClip(AnimKnownIds.ClipIdle);
            pGc.SetDirection(AnimDirection8.South);
#if !UNITY_5_3_OR_NEWER
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) pGc.SetDirection(AnimDirection8.South);
            long afterSame = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) pGc.SetDirection((AnimDirection8)((i & 3) * 2));
            long afterTurn = GC.GetAllocatedBytesForCurrentThread();
            Assert.That(afterSame - before, Is.EqualTo(0L));
            Assert.That(afterTurn - afterSame, Is.EqualTo(0L));
#else
            for (int i = 0; i < 16; i++) pGc.SetDirection((AnimDirection8)((i & 3) * 2));
            Assert.That(pGc.Direction, Is.EqualTo(AnimDirection8.West));
#endif
        }

        [Test]
        public void DualReviewR2CoreRegressions_ActionDirectionContact_SixStageCancel_HoldLastBlob_PointWindow_AndConcurrentInit()
        {
            var buf = new AnimMarkerHit[16];

            // Astra-R2-I1: Asymmetric Four attack direction change must fire contact@0.18s EXACTLY ONCE in both directions
            const string asymAtkJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""r2.asym.atk"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""directionMode"": ""Four"", ""isOffensive"": true,
    ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.18, ""frameIndex"": 0 } ],
    ""tracks"": [
      { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] },
      { ""direction"": ""East"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
      { ""direction"": ""North"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
      { ""direction"": ""West"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] }
    ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(asymAtkJson, out AnimLibraryBlob asymAtk, out string err1), Is.True, err1);
            // South 0.20s -> switch East -> finish: contact must NOT double-fire
            var p1 = new LayeredAnimPlayer(asymAtk);
            var end1 = new List<AnimEndReason>(); p1.ActionEnded += (_, r) => end1.Add(r);
            p1.SetDirection(AnimDirection8.South);
            p1.PlayAction(AnimKnownIds.ClipBasicAttack, 10);
            p1.Advance(0.20d, buf, out int c1a);
            p1.SetDirection(AnimDirection8.East);
            p1.Advance(0.20d, buf, out int c1b);
            p1.Advance(0.20d, buf, out int c1c);
            Assert.That(c1a + c1b + c1c, Is.EqualTo(1), "South->East mid-attack must fire contact exactly once.");
            Assert.That(end1, Is.EqualTo(new[] { AnimEndReason.Completed }));

            // East 0.10s -> switch South -> finish: contact must NOT be skipped
            var p2 = new LayeredAnimPlayer(asymAtk);
            var end2 = new List<AnimEndReason>(); p2.ActionEnded += (_, r) => end2.Add(r);
            p2.SetDirection(AnimDirection8.East);
            p2.PlayAction(AnimKnownIds.ClipBasicAttack, 10);
            p2.Advance(0.10d, buf, out int c2a);
            p2.SetDirection(AnimDirection8.South);
            int c2Total = c2a;
            for (int i = 0; i < 5; i++) { p2.Advance(0.20d, buf, out int cStep); c2Total += cStep; }
            Assert.That(c2Total, Is.EqualTo(1), "East->South mid-attack must fire contact exactly once.");
            Assert.That(end2, Is.EqualTo(new[] { AnimEndReason.Completed }));

            // Astra-R2-I4: Full 6-stage A(Enter->Main->Exit) -> cancel -> B(Enter->Main->Exit) single-step vs split-step parity
            const string sixStageJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""r2.six.stage"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [
    { ""clipId"": ""a.enter"", ""loopMode"": ""Once"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] },
    { ""clipId"": ""a.exit"",  ""loopMode"": ""Once"", ""windows"": [ { ""windowId"": ""cancel"", ""startSeconds"": 0.02, ""endSeconds"": 0.02 } ],
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] },
    { ""clipId"": ""a.main"",  ""loopMode"": ""Once"", ""enterClipId"": ""a.enter"", ""exitClipId"": ""a.exit"",
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] },
    { ""clipId"": ""b.enter"", ""loopMode"": ""Once"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] },
    { ""clipId"": ""b.exit"",  ""loopMode"": ""Once"", ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.02, ""frameIndex"": 0 } ],
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] },
    { ""clipId"": ""b.main"",  ""loopMode"": ""Once"", ""enterClipId"": ""b.enter"", ""exitClipId"": ""b.exit"",
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 40 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(sixStageJson, out AnimLibraryBlob sixLib, out string err6), Is.True, err6);
            var pSingle = new LayeredAnimPlayer(sixLib);
            var endS = new List<AnimEndReason>(); pSingle.ActionEnded += (_, r) => endS.Add(r);
            pSingle.PlayAction(AnimStableId.From("a.main"), 10);
            pSingle.TryQueueCancelAction(AnimStableId.From("b.main"), AnimStableId.From("cancel"), 10);
            pSingle.Advance(0.24d, buf, out int mSingle);

            var pSplit = new LayeredAnimPlayer(sixLib);
            var endP = new List<AnimEndReason>(); pSplit.ActionEnded += (_, r) => endP.Add(r);
            pSplit.PlayAction(AnimStableId.From("a.main"), 10);
            pSplit.TryQueueCancelAction(AnimStableId.From("b.main"), AnimStableId.From("cancel"), 10);
            pSplit.Advance(0.12d, buf, out int mSplit1);
            pSplit.Advance(0.12d, buf, out int mSplit2);
            Assert.That(mSingle, Is.EqualTo(1));
            Assert.That(mSplit1 + mSplit2, Is.EqualTo(1));
            Assert.That(endS, Is.EqualTo(endP));
            Assert.That(endS, Is.EqualTo(new[] { AnimEndReason.Interrupted, AnimEndReason.Completed }));

            // Astra-R2-I5: Pre-compiled HoldLast Blob with (double)0.1f marker fires ONCE, never repeats on held frames
            var rawBlob = new AnimLibraryBlob
            {
                LibraryId = AnimStableId.From("r2.raw.holdlast"),
                Atlases = new[] { new AnimAtlasBlob { PixelsPerUnit = 32, CanvasWidth = 32, CanvasHeight = 32, Columns = 1, Rows = 1 } },
                Clips = new[] { new AnimClipBlob { ClipId = AnimStableId.From("hold"), LoopMode = AnimLoopMode.HoldLast, DirectionMode = AnimDirectionMode.Single, TrackStart = 0, TrackCount = 1, MarkerStart = 0, MarkerCount = 1, PrimaryDurationMs = 100 } },
                Tracks = new[] { new AnimTrackBlob { Direction = AnimDirection8.South, FrameStart = 0, FrameCount = 1, TotalDurationMs = 100 } },
                Frames = new[] { new AnimFrameBlob { CellCol = 0, CellRow = 0, DurationMs = 100 } },
                Markers = new[] { new AnimMarkerBlob { MarkerId = AnimKnownIds.MarkerContact, TimeSeconds = (double)0.1f, FrameIndex = 0 } }
            };
            var pHold = new LayeredAnimPlayer(rawBlob);
            pHold.PlayAction(AnimStableId.From("hold"), 10);
            pHold.Advance(0.12d, buf, out int h0);
            pHold.Advance(0.016d, buf, out int h1);
            pHold.Advance(0.016d, buf, out int h2);
            pHold.Advance(0.016d, buf, out int h3);
            Assert.That(new[] { h0, h1, h2, h3 }, Is.EqualTo(new[] { 1, 0, 0, 0 }));

            // Astra-R2-I6 / Neon-R2-M4: Float-rounded clip-end point window [0.1f, 0.1f] parses cleanly; reversed still fails
            string ptWinJson = $@"{{
  ""schemaVersion"": 1, ""libraryId"": ""r2.pt.win"",
  ""atlas"": {{ ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 }},
  ""clips"": [ {{ ""clipId"": ""atk"", ""loopMode"": ""Once"",
    ""windows"": [ {{ ""windowId"": ""cancel"", ""startSeconds"": {((double)0.1f).ToString("R", System.Globalization.CultureInfo.InvariantCulture)}, ""endSeconds"": {((double)0.1f).ToString("R", System.Globalization.CultureInfo.InvariantCulture)} }} ],
    ""tracks"": [ {{ ""direction"": ""South"", ""frames"": [ {{ ""col"": 0, ""row"": 0, ""durationMs"": 100 }} ] }} ] }} ]
}}";
            Assert.That(AnimLibraryJsonCodec.TryParse(ptWinJson, out AnimLibraryBlob ptWinLib, out string ptErr), Is.True, ptErr);
            Assert.That(ptWinLib.Windows[0].StartSeconds, Is.EqualTo(0.1d));
            Assert.That(ptWinLib.Windows[0].EndSeconds, Is.EqualTo(0.1d));
            const string revWinJson = @"{ ""schemaVersion"": 1, ""libraryId"": ""r2.rev.win"", ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 }, ""clips"": [ { ""clipId"": ""atk"", ""loopMode"": ""Once"", ""windows"": [ { ""windowId"": ""cancel"", ""startSeconds"": 0.09, ""endSeconds"": 0.05 } ], ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] } ] }";
            Assert.That(AnimLibraryJsonCodec.TryParse(revWinJson, out _, out _), Is.False);

            // Astra-R2-M1: RequestActionExit when current direction lost its track ends as Interrupted (not Completed)
            const string partialDirJson = @"{ ""schemaVersion"": 1, ""libraryId"": ""r2.req.exit"", ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 }, ""clips"": [ { ""clipId"": ""attack.basic"", ""loopMode"": ""Once"", ""directionMode"": ""Four"", ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 100 } ] } ] } ] }";
            Assert.That(AnimLibraryJsonCodec.TryParse(partialDirJson, out AnimLibraryBlob partExitLib, out _), Is.True);
            var pExit = new LayeredAnimPlayer(partExitLib);
            var exitReasons = new List<AnimEndReason>(); pExit.ActionEnded += (_, r) => exitReasons.Add(r);
            pExit.SetDirection(AnimDirection8.South);
            AnimActionHandle hExit = pExit.PlayAction(AnimKnownIds.ClipBasicAttack, 10);
            pExit.SetDirection(AnimDirection8.East);
            Assert.That(pExit.RequestActionExit(hExit), Is.True);
            Assert.That(exitReasons, Is.EqualTo(new[] { AnimEndReason.Interrupted }));

            // Astra-R2-M3: Concurrent cold EnsureIndices on shared unsorted Blob must never lose or corrupt markers
            for (int round = 0; round < 32; round++)
            {
                var shared = new AnimLibraryBlob
                {
                    LibraryId = AnimStableId.From("r2.conc"),
                    Atlases = new[] { new AnimAtlasBlob { PixelsPerUnit = 32, CanvasWidth = 32, CanvasHeight = 32, Columns = 1, Rows = 1 } },
                    Clips = new[] { new AnimClipBlob { ClipId = AnimKnownIds.ClipIdle, LoopMode = AnimLoopMode.Loop, DirectionMode = AnimDirectionMode.Single, TrackStart = 0, TrackCount = 1, MarkerStart = 0, MarkerCount = 8, PrimaryDurationMs = 1000 } },
                    Tracks = new[] { new AnimTrackBlob { Direction = AnimDirection8.South, FrameStart = 0, FrameCount = 1, TotalDurationMs = 1000 } },
                    Frames = new[] { new AnimFrameBlob { CellCol = 0, CellRow = 0, DurationMs = 1000 } },
                    Markers = new AnimMarkerBlob[8]
                };
                for (int i = 0; i < 8; i++)
                    shared.Markers[i] = new AnimMarkerBlob { MarkerId = AnimStableId.From("m"), TimeSeconds = (8 - i) * 0.1d, Payload = $"p{8 - i}" };
                using var barrier = new System.Threading.Barrier(2);
                var t1 = System.Threading.Tasks.Task.Run(() => { barrier.SignalAndWait(); new LayeredAnimPlayer(shared).SetBaseClip(AnimKnownIds.ClipIdle); });
                var t2 = System.Threading.Tasks.Task.Run(() => { barrier.SignalAndWait(); new LayeredAnimPlayer(shared).SetBaseClip(AnimKnownIds.ClipIdle); });
                System.Threading.Tasks.Task.WaitAll(t1, t2);
                for (int i = 0; i < 8; i++)
                    Assert.That(shared.Markers[i].Payload, Is.EqualTo($"p{i + 1}"));
            }

            // Astra-R3-I1: Long->short direction switch on Enter/Main must NOT re-consume elapsed time into next stage (frozen & unfrozen)
            const string longShortEnterJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""r3.long.short.enter"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [
    { ""clipId"": ""atk.enter"", ""loopMode"": ""Once"", ""directionMode"": ""Four"",
      ""tracks"": [
        { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] },
        { ""direction"": ""East"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
        { ""direction"": ""North"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
        { ""direction"": ""West"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] }
      ] },
    { ""clipId"": ""atk.main"", ""loopMode"": ""Once"", ""enterClipId"": ""atk.enter"",
      ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.18, ""frameIndex"": 0 } ],
      ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 250 } ] } ] }
  ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(longShortEnterJson, out AnimLibraryBlob lseLib, out string lseErr), Is.True, lseErr);
            var pFreeze = new LayeredAnimPlayer(lseLib);
            var freezeEnds = new List<AnimEndReason>(); pFreeze.ActionEnded += (_, r) => freezeEnds.Add(r);
            pFreeze.SetDirection(AnimDirection8.South);
            pFreeze.PlayAction(AnimStableId.From("atk.main"), 10);
            pFreeze.Advance(0.25d, buf, out _); pFreeze.Advance(0.25d, buf, out _); pFreeze.Advance(0.25d, buf, out _);
            pFreeze.SetDirection(AnimDirection8.East);
            using (pFreeze.AcquireSpeedLease(0d))
            {
                pFreeze.Advance(0.016d, buf, out int frozenMc);
                Assert.That(frozenMc, Is.EqualTo(0), "Frozen speed=0 must not jump into Main or fire contact.");
                Assert.That(freezeEnds, Is.Empty);
                Assert.That(pFreeze.HasActiveAction, Is.True);
            }
            // Unfrozen 0.016s: transitions Enter->Main with ONLY 0.016s overflow (not 0.266s!), so contact@0.18s has NOT fired yet
            pFreeze.Advance(0.016d, buf, out int firstMainMc);
            Assert.That(firstMainMc, Is.EqualTo(0), "Only current step 0.016s overflows into Main, not elapsed 0.25s.");
            Assert.That(freezeEnds, Is.Empty);
            pFreeze.Advance(0.20d, buf, out int hitMc);
            Assert.That(hitMc, Is.EqualTo(1));

            // Astra-R3-M2: Cold AnimMath.IsWindowActiveAt on unindexed pre-compiled Blob matches warm result
            var coldWinBlob = new AnimLibraryBlob
            {
                LibraryId = AnimStableId.From("r3.cold.win"),
                Atlases = new[] { new AnimAtlasBlob { PixelsPerUnit = 32, CanvasWidth = 32, CanvasHeight = 32, Columns = 1, Rows = 1 } },
                Clips = new[] { new AnimClipBlob { ClipId = AnimStableId.From("hold"), LoopMode = AnimLoopMode.HoldLast, DirectionMode = AnimDirectionMode.Single, TrackStart = 0, TrackCount = 1, WindowStart = 0, WindowCount = 1, PrimaryDurationMs = 100 } },
                Tracks = new[] { new AnimTrackBlob { Direction = AnimDirection8.South, FrameStart = 0, FrameCount = 1, TotalDurationMs = 100 } },
                Frames = new[] { new AnimFrameBlob { CellCol = 0, CellRow = 0, DurationMs = 100 } },
                Windows = new[] { new AnimWindowBlob { WindowId = AnimStableId.From("cancel"), StartSeconds = (double)0.1f, EndSeconds = (double)0.1f } }
            };
            Assert.That(AnimMath.IsWindowActiveAt(coldWinBlob, 0, AnimStableId.From("cancel"), 0.1d), Is.True);

            // Astra-R3F-I3: Exact 0.22s boundary on 6-stage chain (single 0.22d vs split 0.11d+0.11d) + follow-up same-priority non-restart acceptance
            var pEx1 = new LayeredAnimPlayer(sixLib);
            var endEx1 = new List<AnimEndReason>(); pEx1.ActionEnded += (_, r) => endEx1.Add(r);
            pEx1.PlayAction(AnimStableId.From("a.main"), 10);
            pEx1.TryQueueCancelAction(AnimStableId.From("b.main"), AnimStableId.From("cancel"), 10);
            pEx1.Advance(0.22d, buf, out int mEx1);

            var pEx2 = new LayeredAnimPlayer(sixLib);
            var endEx2 = new List<AnimEndReason>(); pEx2.ActionEnded += (_, r) => endEx2.Add(r);
            pEx2.PlayAction(AnimStableId.From("a.main"), 10);
            pEx2.TryQueueCancelAction(AnimStableId.From("b.main"), AnimStableId.From("cancel"), 10);
            pEx2.Advance(0.11d, buf, out int mEx2a);
            pEx2.Advance(0.11d, buf, out int mEx2b);
            Assert.That(mEx1, Is.EqualTo(1));
            Assert.That(mEx2a + mEx2b, Is.EqualTo(1));
            Assert.That(pEx1.HasActiveAction, Is.False);
            Assert.That(pEx2.HasActiveAction, Is.False);
            Assert.That(endEx1, Is.EqualTo(endEx2));
            Assert.That(pEx1.PlayAction(AnimStableId.From("a.main"), 10, 1d, allowSamePriorityRestart: false).IsValid, Is.True);
            Assert.That(pEx2.PlayAction(AnimStableId.From("a.main"), 10, 1d, allowSamePriorityRestart: false).IsValid, Is.True);

            // Astra-R3F-M1: Cold multi-track TryGetWindowOverlapTime on unindexed pre-compiled Blob matches warm result
            var coldMultiBlob = new AnimLibraryBlob
            {
                LibraryId = AnimStableId.From("r3f.cold.multi"),
                Atlases = new[] { new AnimAtlasBlob { PixelsPerUnit = 32, CanvasWidth = 32, CanvasHeight = 32, Columns = 1, Rows = 1 } },
                Clips = new[] { new AnimClipBlob { ClipId = AnimStableId.From("c"), LoopMode = AnimLoopMode.Once, DirectionMode = AnimDirectionMode.Four, TrackStart = 0, TrackCount = 2, WindowStart = 0, WindowCount = 1, PrimaryDurationMs = 100 } },
                Tracks = new[]
                {
                    new AnimTrackBlob { Direction = AnimDirection8.South, FrameStart = 0, FrameCount = 1, TotalDurationMs = 100 },
                    new AnimTrackBlob { Direction = AnimDirection8.East, FrameStart = 1, FrameCount = 1, TotalDurationMs = 200 }
                },
                Frames = new[] { new AnimFrameBlob { DurationMs = 100 }, new AnimFrameBlob { DurationMs = 200 } },
                Windows = new[] { new AnimWindowBlob { WindowId = AnimStableId.From("cancel"), StartSeconds = (double)0.1f, EndSeconds = (double)0.1f } }
            };
            bool coldOv = AnimMath.TryGetWindowOverlapTime(coldMultiBlob, 0, AnimStableId.From("cancel"), 0d, 0.1d, 0.2d, false, out _);
            bool warmOv = AnimMath.TryGetWindowOverlapTime(coldMultiBlob, 0, AnimStableId.From("cancel"), 0d, 0.1d, 0.2d, false, out _);
            Assert.That(coldOv, Is.True);
            Assert.That(warmOv, Is.EqualTo(coldOv));

            // Astra-R3F-I4: Same-clip cancel in single step stamps Gen-2 ActionGeneration on Gen-2 contact marker
            const string sameCancelJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""r3f.same.cancel"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 1, ""rows"": 1 },
  ""clips"": [ { ""clipId"": ""attack.basic"", ""loopMode"": ""Once"",
    ""windows"": [ { ""windowId"": ""cancel"", ""startSeconds"": 0.05, ""endSeconds"": 0.05 } ],
    ""markers"": [ { ""markerId"": ""contact"", ""timeSeconds"": 0.10, ""frameIndex"": 0 } ],
    ""tracks"": [ { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 200 } ] } ] } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(sameCancelJson, out AnimLibraryBlob scLib, out _), Is.True);
            var pSc = new LayeredAnimPlayer(scLib);
            AnimActionHandle scH1 = pSc.PlayAction(AnimKnownIds.ClipBasicAttack, 10);
            AnimActionHandle scH2 = pSc.TryQueueCancelAction(AnimKnownIds.ClipBasicAttack, AnimStableId.From("cancel"), 10);
            pSc.Advance(0.20d, buf, out int scMc);
            Assert.That(scMc, Is.EqualTo(1));
            Assert.That(buf[0].ActionGeneration, Is.EqualTo(scH2.Generation));
            Assert.That(buf[0].ActionGeneration, Is.Not.EqualTo(scH1.Generation));
        }
    }
}
