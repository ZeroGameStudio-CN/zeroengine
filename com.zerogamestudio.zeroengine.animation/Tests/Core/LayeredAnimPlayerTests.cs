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

            // 5) P5-I4: Asymmetric multi-direction tracks advance at 1:1 authored speed via PrimaryDurationSeconds
            const string asymJson = @"{
  ""schemaVersion"": 1, ""libraryId"": ""test.asym.dir"",
  ""atlas"": { ""pixelsPerUnit"": 32, ""canvasWidth"": 32, ""canvasHeight"": 32, ""footRow"": 0, ""columns"": 2, ""rows"": 1 },
  ""clips"": [ {
    ""clipId"": ""run"", ""loopMode"": ""Loop"", ""directionMode"": ""Four"", ""metersPerCycle"": 4.0,
    ""tracks"": [
      { ""direction"": ""South"", ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 500 } ] },
      { ""direction"": ""East"",  ""frames"": [ { ""col"": 0, ""row"": 0, ""durationMs"": 1000 } ] }
    ]
  } ]
}";
            Assert.That(AnimLibraryJsonCodec.TryParse(asymJson, out AnimLibraryBlob asymLib, out _), Is.True);
            var ap = new LayeredAnimPlayer(asymLib);
            ap.SetBaseClip(AnimKnownIds.ClipRun);
            ap.SetDirection(AnimDirection8.East);
            // Speed = 8 m/s (4.0m / 0.5s primary). In 0.5s (4.0m), East track (1.0s duration) must advance exactly 0.5s (NOT 1.0s!)
            ap.AdvanceDistance(4.0d, 0.5d, buf, out _);
            Assert.That(ap.CurrentSample.ClipTimeSeconds, Is.EqualTo(0.5d).Within(1e-5d));
        }
    }
}
