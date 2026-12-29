using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Multiplayer.Presence;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.Presence
{
    public sealed class PointerPresenceTests
    {
        private static readonly SessionId TestSession = new SessionId("sess-pointer-01");

        [Test]
        public void Quantizer_RejectsNonFiniteOutOfBoundsAndZeroExtentWorldBounds()
        {
            Assert.That(PointerQuantizer.TryQuantizeNormalized(float.NaN, out _), Is.False);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(float.PositiveInfinity, out _), Is.False);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(float.NegativeInfinity, out _), Is.False);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(-0.001f, out _), Is.False);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(1.001f, out _), Is.False);

            Assert.That(PointerQuantizer.TryQuantizeNormalized(0f, out ushort qZero), Is.True);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(0.5f, out ushort qHalf), Is.True);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(1f, out ushort qOne), Is.True);
            Assert.That(PointerQuantizer.DequantizeNormalized(qZero), Is.EqualTo(0f).Within(1e-5f));
            Assert.That(PointerQuantizer.DequantizeNormalized(qHalf), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(PointerQuantizer.DequantizeNormalized(qOne), Is.EqualTo(1f).Within(1e-5f));

            PointerWorldBounds zeroExtentX = PointerWorldBounds.Create2D(10f, 10f, 0f, 100f);
            PointerWorldBounds invertedY = PointerWorldBounds.Create2D(0f, 100f, 50f, 10f);
            PointerWorldBounds nanBounds = PointerWorldBounds.Create3D(0f, float.NaN, 0f, 10f, 0f, 10f);
            PointerWorldBounds flatZ = PointerWorldBounds.Create2D(-50f, 50f, -25f, 25f, mapVersion: 2u);

            Assert.That(zeroExtentX.IsValid2D, Is.False);
            Assert.That(invertedY.IsValid2D, Is.False);
            Assert.That(nanBounds.IsValid3D, Is.False);
            Assert.That(flatZ.IsValid2D, Is.True);
            Assert.That(flatZ.IsValid3D, Is.False);

            Assert.That(PointerQuantizer.TryQuantizePosition(
                PointerCoordinateSpace.World2D, 0f, 0f, 0f, in zeroExtentX, out _, out _, out _), Is.False);
            Assert.That(PointerQuantizer.TryQuantizePosition(
                PointerCoordinateSpace.World3D, 0f, 0f, 0f, in flatZ, out _, out _, out _), Is.False);

            // Out-of-bounds rejected when clamp == false.
            Assert.That(PointerQuantizer.TryQuantizePosition(
                PointerCoordinateSpace.World2D, 55f, 0f, 0f, in flatZ, out _, out _, out _, clamp: false), Is.False);

            // Valid 3D round-trip.
            PointerWorldBounds bounds3D = PointerWorldBounds.Create3D(-100f, 100f, -50f, 150f, 0f, 40f, mapVersion: 7u);
            Assert.That(PointerQuantizer.TryQuantizePosition(
                PointerCoordinateSpace.World3D, 25f, 50f, 10f, in bounds3D, out ushort qx, out ushort qy, out ushort qz), Is.True);
            Assert.That(PointerQuantizer.TryDequantizePosition(
                PointerCoordinateSpace.World3D, qx, qy, qz, in bounds3D, out float dx, out float dy, out float dz), Is.True);
            Assert.That(dx, Is.EqualTo(25f).Within(0.01f));
            Assert.That(dy, Is.EqualTo(50f).Within(0.01f));
            Assert.That(dz, Is.EqualTo(10f).Within(0.01f));
        }

        [Test]
        public void SequenceWrapAround_SkipsZeroAndRejectsExactHalfRange()
        {
            Assert.That(PointerPresenceConstants.NextSequence(uint.MaxValue), Is.EqualTo(1u));
            Assert.That(PointerPresenceConstants.NextSequence(0u), Is.EqualTo(1u));

            PointerPresenceAuthority authority = new PointerPresenceAuthority();
            authority.ConfigureSession(TestSession, 1u, SessionTopology.ListenHost, localSeatIndex: 0);
            authority.OnSeatBound(0, 10ul, new PlatformUserId("u0"));

            PointerPresenceMirror mirror = new PointerPresenceMirror();
            mirror.BeginSession(TestSession, 1u, localSeatIndex: 1, isEnabled: true, gateGeneration: authority.GateGeneration);

            // Sequence 0u is always rejected.
            PointerPoseSample seqZero = MakePose(0u, 0, 10ul, authority.GateGeneration, 0.2f, 0.2f);
            Assert.That(authority.SubmitClientPose(in seqZero, 1.0, out _), Is.EqualTo(PointerIngressResult.InvalidPayload));
            Assert.That(mirror.ApplyPose(in seqZero, 1.0), Is.False);

            // Accept uint.MaxValue - 1, then uint.MaxValue, then wrap to 1u (skipping 0u).
            PointerPoseSample s1 = MakePose(uint.MaxValue - 1u, 0, 10ul, authority.GateGeneration, 0.2f, 0.3f);
            PointerPoseSample s2 = MakePose(uint.MaxValue, 0, 10ul, authority.GateGeneration, 0.4f, 0.5f);
            PointerPoseSample s3 = MakePose(1u, 0, 10ul, authority.GateGeneration, 0.6f, 0.7f);

            Assert.That(authority.SubmitClientPose(in s1, 1.0, out PointerPoseSample a1), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(authority.SubmitClientPose(in s2, 1.1, out PointerPoseSample a2), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(authority.SubmitClientPose(in s3, 1.2, out PointerPoseSample a3), Is.EqualTo(PointerIngressResult.Accepted));

            Assert.That(mirror.ApplyPose(in a1, 1.0), Is.True);
            Assert.That(mirror.ApplyPose(in a2, 1.1), Is.True);
            Assert.That(mirror.ApplyPose(in a3, 1.2), Is.True);
            Assert.That(mirror.TryGetSeatView(0, out PointerMirrorSeatView view), Is.True);
            Assert.That(view.LastPoseSequence, Is.EqualTo(1u));

            // Exact half-range distance (1u + 0x80000000u) is ambiguous and MUST be rejected.
            uint ambiguousSeq = unchecked(1u + 0x80000000u);
            PointerPoseSample sAmbiguous = MakePose(ambiguousSeq, 0, 10ul, authority.GateGeneration, 0.9f, 0.9f);
            Assert.That(authority.SubmitClientPose(in sAmbiguous, 1.3, out _), Is.EqualTo(PointerIngressResult.StaleSequence));
            Assert.That(mirror.ApplyPose(in sAmbiguous, 1.3), Is.False);
        }

        [Test]
        public void Authority_IngressGateRejectsOutOfOrderUdpAndRateLimiterResetsOnRevoke()
        {
            PointerPresenceBudgetConfig config = new PointerPresenceBudgetConfig(
                new PointerPresenceTierBudget(PointerPresenceBudgetTier.Tier1To4, 20f, ingressRatePerSecond: 2f, ingressBurstTokens: 2f, 1024, 4096, 2),
                PointerPresenceBudgetConfig.Default.Tier5To8,
                PointerPresenceBudgetConfig.Default.Tier9To16,
                PointerPresenceBudgetConfig.Default.Tier17To32);

            PresenceDiagnostics diagnostics = new PresenceDiagnostics();
            PointerPresenceAuthority authority = new PointerPresenceAuthority(config, diagnostics);
            authority.ConfigureSession(TestSession, 1u, SessionTopology.DedicatedServer);
            Assert.That(authority.IsDedicatedServer, Is.True);
            Assert.That(authority.LocalSeatIndex, Is.EqualTo(-1));

            authority.OnSeatBound(2, 100ul, new PlatformUserId("p2"), connectionId: 42);

            // Spoofed connection ID rejected.
            PointerPoseSample spoofed = MakePose(1u, 2, 100ul, authority.GateGeneration, 0.2f, 0.2f);
            Assert.That(authority.SubmitClientPoseFromConnection(99, in spoofed, 1.0, out _), Is.EqualTo(PointerIngressResult.ConnectionMismatch));

            // Accept seq 10, then reject out-of-order seq 9 without overwriting LatestPoseSlot or spending tokens.
            PointerPoseSample seq10 = MakePose(10u, 2, 100ul, authority.GateGeneration, 0.8f, 0.2f);
            PointerPoseSample seq9 = MakePose(9u, 2, 100ul, authority.GateGeneration, 0.1f, 0.1f);
            Assert.That(authority.SubmitClientPoseFromConnection(42, in seq10, 1.0, out _), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(authority.SubmitClientPoseFromConnection(42, in seq9, 1.0, out _), Is.EqualTo(PointerIngressResult.StaleSequence));

            Assert.That(authority.TryGetSeatState(2, out PointerBaselineEntry state), Is.True);
            Assert.That(state.EffectivePoseSequence, Is.EqualTo(10u));
            Assert.That(state.LatestPose.QuantizedX, Is.EqualTo(seq10.QuantizedX));

            // Second burst token succeeds; third at same timestamp is rate-limited.
            PointerPoseSample seq11 = MakePose(11u, 2, 100ul, authority.GateGeneration, 0.85f, 0.2f);
            PointerPoseSample seq12 = MakePose(12u, 2, 100ul, authority.GateGeneration, 0.9f, 0.2f);
            Assert.That(authority.SubmitClientPose(in seq11, 1.0, out _), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(authority.SubmitClientPose(in seq12, 1.0, out _), Is.EqualTo(PointerIngressResult.RateLimited));

            // Revoke seat -> rate limiter & sequence gate cleared; new occupant starts fresh with full burst.
            Assert.That(authority.OnSeatRevoked(2, expectedOccupancyGeneration: 999ul), Is.False);
            Assert.That(authority.OnSeatRevoked(2, expectedOccupancyGeneration: 100ul), Is.True);
            Assert.That(authority.ActiveSeatCount, Is.EqualTo(0));

            authority.OnSeatBound(2, 101ul, new PlatformUserId("p2_new"), connectionId: 55);
            PointerPoseSample newOccSeq1 = MakePose(1u, 2, 101ul, authority.GateGeneration, 0.3f, 0.4f);
            Assert.That(authority.SubmitClientPoseFromConnection(55, in newOccSeq1, 1.0, out _), Is.EqualTo(PointerIngressResult.Accepted));

            PresenceDiagnosticsSnapshot snap = diagnostics.CaptureSnapshot();
            Assert.That(snap.PointerPosesAccepted, Is.EqualTo(3));
            Assert.That(snap.PointerStaleSequenceDrops, Is.EqualTo(1));
            Assert.That(snap.PointerRateLimitDrops, Is.EqualTo(1));
            Assert.That(snap.ActivePointerSeats, Is.EqualTo(1));
        }

        [Test]
        public void CrossChannelWatermarks_HideGateGenerationBaselineAndSeatReuse()
        {
            PointerPresenceAuthority authority = new PointerPresenceAuthority();
            authority.ConfigureSession(TestSession, 1u, SessionTopology.ListenHost, localSeatIndex: 0);
            authority.OnSeatBound(1, 50ul, new PlatformUserId("p1"));

            PointerPresenceMirror mirror = new PointerPresenceMirror();
            mirror.BeginSession(TestSession, 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: authority.GateGeneration);

            // 1. Hide(seq=100) beats late Pose(100) and Pose(99), but accepts Pose(101).
            PointerActionEvent hide100 = new PointerActionEvent(
                actionSequence: 1u,
                seatIndex: 1,
                occupancyGeneration: 50ul,
                gateGeneration: authority.GateGeneration,
                actionKind: PointerActionKind.Hide,
                coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                inputSource: PointerInputSourceKind.Touch,
                quantizedX: 0,
                quantizedY: 0,
                effectivePoseSequence: 100u);

            Assert.That(authority.SubmitClientAction(in hide100, 1.0, out PointerActionEvent authHide100), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(mirror.ApplyAction(in authHide100, 1.0), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView hiddenView), Is.True);
            Assert.That(hiddenView.IsVisible, Is.False);

            PointerPoseSample latePose100 = MakePose(100u, 1, 50ul, authority.GateGeneration, 0.5f, 0.5f);
            PointerPoseSample latePose99 = MakePose(99u, 1, 50ul, authority.GateGeneration, 0.4f, 0.4f);
            Assert.That(authority.SubmitClientPose(in latePose100, 1.1, out _), Is.EqualTo(PointerIngressResult.StaleSequence));
            Assert.That(mirror.ApplyPose(in latePose100, 1.1), Is.False);
            Assert.That(mirror.ApplyPose(in latePose99, 1.1), Is.False);

            PointerPoseSample pose101 = MakePose(101u, 1, 50ul, authority.GateGeneration, 0.75f, 0.25f);
            Assert.That(authority.SubmitClientPose(in pose101, 1.2, out PointerPoseSample authPose101), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(mirror.ApplyPose(in authPose101, 1.2), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView visibleView), Is.True);
            Assert.That(visibleView.IsVisible, Is.True);
            // First-frame snap after Hide!
            Assert.That(visibleView.CurrentX, Is.EqualTo(visibleView.TargetX).Within(1e-5f));
            Assert.That(visibleView.CurrentY, Is.EqualTo(visibleView.TargetY).Within(1e-5f));

            // 2. Late Hide(100) arriving AFTER Pose(101) must NOT hide Pose(101).
            PointerActionEvent lateHideAction = new PointerActionEvent(
                actionSequence: 2u,
                seatIndex: 1,
                occupancyGeneration: 50ul,
                gateGeneration: authority.GateGeneration,
                actionKind: PointerActionKind.Hide,
                coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                inputSource: PointerInputSourceKind.Touch,
                quantizedX: 0,
                quantizedY: 0,
                effectivePoseSequence: 100u);
            Assert.That(mirror.ApplyAction(in lateHideAction, 1.25), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out visibleView), Is.True);
            Assert.That(visibleView.IsVisible, Is.True);

            // 3. Late Baseline(50, Style v2) NEVER regresses live Pose(101) while STILL adopting Style v2!
            PointerBaselineSnapshot staleBaseline = new PointerBaselineSnapshot(
                TestSession,
                1u,
                isEnabled: true,
                gateGeneration: authority.GateGeneration,
                worldBounds: default(PointerWorldBounds),
                entries: new PointerBaselineEntry[]
                {
                    new PointerBaselineEntry(
                        seatIndex: 1,
                        occupancyGeneration: 50ul,
                        gateGeneration: authority.GateGeneration,
                        effectivePoseSequence: 50u,
                        isHidden: true,
                        hasPose: true,
                        latestPose: MakePose(50u, 1, 50ul, authority.GateGeneration, 0.1f, 0.1f),
                        styleVersion: 2u,
                        styleKey: "cursor_gold")
                });
            Assert.That(mirror.ApplyBaseline(in staleBaseline, 1.3), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView afterBaseline), Is.True);
            Assert.That(afterBaseline.IsVisible, Is.True);
            Assert.That(afterBaseline.LastPoseSequence, Is.EqualTo(101u));
            Assert.That(afterBaseline.TargetX, Is.EqualTo(0.75f).Within(1e-3f));
            Assert.That(afterBaseline.StyleVersion, Is.EqualTo(2u));
            Assert.That(afterBaseline.StyleKey, Is.EqualTo("cursor_gold"));

            // 4. PhaseGate disable/enable bumps GateGeneration -> old GateGeneration poses drop unconditionally.
            uint oldGate = authority.GateGeneration;
            uint disabledGate = authority.SetEnabled(false);
            Assert.That(disabledGate, Is.Not.EqualTo(oldGate));
            Assert.That(mirror.ApplyGateState(false, disabledGate), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView disabledView), Is.True);
            Assert.That(disabledView.IsVisible, Is.False);

            uint reenabledGate = authority.SetEnabled(true);
            Assert.That(mirror.ApplyGateState(true, reenabledGate), Is.True);

            PointerPoseSample staleGatePose = MakePose(102u, 1, 50ul, oldGate, 0.2f, 0.8f);
            Assert.That(authority.SubmitClientPose(in staleGatePose, 2.0, out _), Is.EqualTo(PointerIngressResult.StaleGateGeneration));
            Assert.That(mirror.ApplyPose(in staleGatePose, 2.0), Is.False);

            // Re-enabled pose snaps on first frame without flying from old position (0.75, 0.25).
            PointerPoseSample freshGatePose = MakePose(103u, 1, 50ul, reenabledGate, 0.1f, 0.9f);
            Assert.That(authority.SubmitClientPose(in freshGatePose, 2.1, out PointerPoseSample authFresh), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(mirror.ApplyPose(in authFresh, 2.1), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView snappedView), Is.True);
            Assert.That(snappedView.CurrentX, Is.EqualTo(snappedView.TargetX).Within(1e-5f));
            Assert.That(snappedView.CurrentY, Is.EqualTo(snappedView.TargetY).Within(1e-5f));

            // 5. Seat revoke + rebind with higher OccupancyGeneration drops stale occupant poses.
            mirror.OnSeatRevoked(1, 50ul);
            PointerPoseSample ghostPose = MakePose(104u, 1, 50ul, reenabledGate, 0.5f, 0.5f);
            Assert.That(mirror.ApplyPose(in ghostPose, 2.2), Is.False);

            PointerPoseSample newOccPose = MakePose(1u, 1, 51ul, reenabledGate, 0.4f, 0.6f);
            Assert.That(mirror.ApplyPose(in newOccPose, 2.3), Is.True);
            Assert.That(mirror.ApplyPose(in ghostPose, 2.4), Is.False);
        }

        [Test]
        public void Mirror_AdaptiveDistanceBoostSmoothingAndTouchVirtualCursorIdleFadeOut()
        {
            float tSmall = PointerPresenceMirror.ComputeSmoothingFactor(18f, 0.016f, 0.02f);
            float tLarge = PointerPresenceMirror.ComputeSmoothingFactor(18f, 0.016f, 0.80f);
            float expectedBase = 1f - (float)Math.Exp(-18f * 0.016f);
            Assert.That(tSmall, Is.EqualTo(expectedBase + (0.02f * 2f) * 0.25f).Within(1e-5f));
            Assert.That(tLarge, Is.EqualTo(expectedBase + 0.25f).Within(1e-5f));
            Assert.That(tLarge, Is.GreaterThan(tSmall));

            PointerMirrorSmoothingConfig cfg = new PointerMirrorSmoothingConfig(
                lerpSpeed: 10f,
                touchIdleFadeDelaySeconds: 1.0f,
                touchIdleFadeDurationSeconds: 0.5f,
                virtualCursorIdleFadeDelaySeconds: 2.0f,
                virtualCursorIdleFadeDurationSeconds: 0.5f);

            PointerPresenceMirror mirror = new PointerPresenceMirror(cfg);
            mirror.BeginSession(TestSession, 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: 1u);

            // Seat 1: Touch; Seat 2: Mouse; Seat 3: VirtualCursor
            PointerPoseSample touch1 = MakePose(1u, 1, 10ul, 1u, 0.1f, 0.1f, PointerInputSourceKind.Touch);
            PointerPoseSample mouse1 = MakePose(1u, 2, 10ul, 1u, 0.2f, 0.2f, PointerInputSourceKind.Mouse);
            PointerPoseSample vcursor1 = MakePose(1u, 3, 10ul, 1u, 0.3f, 0.3f, PointerInputSourceKind.VirtualCursor);

            Assert.That(mirror.ApplyPose(in touch1, 10.0), Is.True);
            Assert.That(mirror.ApplyPose(in mouse1, 10.0), Is.True);
            Assert.That(mirror.ApplyPose(in vcursor1, 10.0), Is.True);

            // Second touch pose interpolates smoothly (not instant snap).
            PointerPoseSample touch2 = MakePose(2u, 1, 10ul, 1u, 0.9f, 0.9f, PointerInputSourceKind.Touch);
            Assert.That(mirror.ApplyPose(in touch2, 10.05), Is.True);
            mirror.Tick(0.016f, 10.066);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView midLerp), Is.True);
            Assert.That(midLerp.CurrentX, Is.GreaterThan(0.1f).And.LessThan(0.9f));

            // Halfway through Touch fade (last update 10.05, delay 1.0 -> fade 11.05..11.55).
            mirror.Tick(0.016f, 11.30);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView touchFading), Is.True);
            Assert.That(touchFading.IsVisible, Is.True);
            Assert.That(touchFading.Alpha, Is.EqualTo(0.5f).Within(0.05f));

            // Touch fully faded out at 11.60; Mouse remains fully visible; VirtualCursor still waiting (delay 2.0 -> 12.0).
            mirror.Tick(0.016f, 11.60);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView touchGone), Is.True);
            Assert.That(touchGone.IsVisible, Is.False);
            Assert.That(touchGone.Alpha, Is.EqualTo(0f));

            Assert.That(mirror.TryGetSeatView(2, out PointerMirrorSeatView mouseStillVisible), Is.True);
            Assert.That(mouseStillVisible.IsVisible, Is.True);
            Assert.That(mouseStillVisible.Alpha, Is.EqualTo(1f));

            Assert.That(mirror.TryGetSeatView(3, out PointerMirrorSeatView vcursorBeforeFade), Is.True);
            Assert.That(vcursorBeforeFade.IsVisible, Is.True);
            Assert.That(vcursorBeforeFade.Alpha, Is.EqualTo(1f));

            // VirtualCursor fades out after 12.55.
            mirror.Tick(0.016f, 12.60);
            Assert.That(mirror.TryGetSeatView(3, out PointerMirrorSeatView vcursorGone), Is.True);
            Assert.That(vcursorGone.IsVisible, Is.False);
            Assert.That(vcursorGone.Alpha, Is.EqualTo(0f));
        }

        [Test]
        public void ThirtyTwoSeatStress_MtuSafeBatchedRoundRobinPumpServesAllSeatsWithoutStarvation()
        {
            // Default 1024B MTU splits 32 seats (64 + 28*34 = 1016B <= 1024B) across 2 MTU-safe batches.
            Assert.That(PointerPresenceBudgetConfig.Default.Tier17To32.MaxPosesPerBatch, Is.EqualTo(28));
            Assert.That(
                PointerPresenceConstants.PoseBatchHeaderBytes +
                PointerPresenceBudgetConfig.Default.Tier17To32.MaxPosesPerBatch * PointerPresenceConstants.PoseWireEntryBytes,
                Is.LessThanOrEqualTo(PointerPresenceConstants.MaxMtuBatchBytes));

            // Tight MTU batch cap (300B => 64 + 6*34 = 268B => max 6 poses per batch, 1 batch per pump)
            // so 32 dirty seats MUST be split across 6 round-robin ticks!
            PointerPresenceTierBudget tightCrowd = new PointerPresenceTierBudget(
                PointerPresenceBudgetTier.Tier17To32,
                maxSendHzPerSeat: 8f,
                ingressRatePerSecond: 100f,
                ingressBurstTokens: 50f,
                maxBatchBytes: 300,
                maxRoomBytesPerSecond: 16384,
                maxBatchesPerPump: 1);

            PointerPresenceBudgetConfig config = new PointerPresenceBudgetConfig(
                PointerPresenceBudgetConfig.Default.Tier1To4,
                PointerPresenceBudgetConfig.Default.Tier5To8,
                PointerPresenceBudgetConfig.Default.Tier9To16,
                tightCrowd);

            PresenceDiagnostics diagnostics = new PresenceDiagnostics();
            PointerPresenceAuthority authority = new PointerPresenceAuthority(config, diagnostics);
            authority.ConfigureSession(TestSession, 3u, SessionTopology.ListenHost, localSeatIndex: 0);

            for (int seat = 0; seat < 32; seat++)
            {
                Assert.That(authority.OnSeatBound(seat, (ulong)(seat + 1), new PlatformUserId("u" + seat)), Is.True);
            }

            Assert.That(authority.CurrentTierBudget.Tier, Is.EqualTo(PointerPresenceBudgetTier.Tier17To32));
            Assert.That(authority.ShouldRelayToSeat(0, 0), Is.False, "ListenHost must not double-deliver to origin seat.");
            Assert.That(authority.ShouldRelayToSeat(0, 1), Is.True);

            // Submit 5 rapid poses per seat -> LatestPoseSlot[32] must coalesce to seq=5 for every seat!
            for (uint seq = 1u; seq <= 5u; seq++)
            {
                for (byte seat = 0; seat < 32; seat++)
                {
                    float norm = (seat + seq) / 40f;
                    PointerPoseSample sample = MakePose(seq, seat, (ulong)(seat + 1), authority.GateGeneration, norm, 1f - norm);
                    Assert.That(authority.SubmitClientPose(in sample, 1.0 + seq * 0.01, out _), Is.EqualTo(PointerIngressResult.Accepted));
                }
            }

            HashSet<byte> pumpedSeats = new HashSet<byte>();
            List<PointerPoseBatch> batches = new List<PointerPoseBatch>();

            // Pump 6 ticks -> should serve all 32 seats via fair round-robin (6*5 + 2 = 32), each batch <= 300B <= 1024B.
            for (int tick = 0; tick < 6; tick++)
            {
                authority.PumpDirtyPoses(0.05d, batch =>
                {
                    batches.Add(batch);
                    Assert.That(batch.EstimatedWireBytes, Is.LessThanOrEqualTo(PointerPresenceConstants.MaxMtuBatchBytes));
                    Assert.That(batch.EstimatedWireBytes, Is.LessThanOrEqualTo(300));
                    for (int i = 0; i < batch.Samples.Count; i++)
                    {
                        PointerPoseSample s = batch.Samples[i];
                        Assert.That(s.Sequence, Is.EqualTo(5u), "LatestPoseSlot must coalesce to newest pose.");
                        pumpedSeats.Add(s.SeatIndex);
                    }
                });
            }

            Assert.That(batches.Count, Is.EqualTo(6));
            Assert.That(pumpedSeats.Count, Is.EqualTo(32), "Every single seat 0..31 must be pumped fairly via round-robin.");

            PresenceDiagnosticsSnapshot snap = diagnostics.CaptureSnapshot();
            Assert.That(snap.PointerPosesAccepted, Is.EqualTo(160));
            Assert.That(snap.PointerPumpBatchesSent, Is.EqualTo(6));
            Assert.That(snap.PointerPumpPosesSent, Is.EqualTo(32));
            Assert.That(snap.PointerPumpBytesSent, Is.GreaterThan(0));
            Assert.That(snap.ActivePointerSeats, Is.EqualTo(32));
        }

        [Test]
        public void CrossChannel_StalePreHideBaselineDoesNotUnhideAndWorldMapVersionMismatchRejected()
        {
            PointerPresenceAuthority authority = new PointerPresenceAuthority();
            authority.ConfigureSession(TestSession, 1u, SessionTopology.DedicatedServer);
            Assert.That(authority.SetWorldBounds(PointerWorldBounds.Create2D(-10f, 10f, -10f, 10f, mapVersion: 4u), PointerCoordinateSpace.World2D), Is.True);
            authority.OnSeatBound(1, 5ul, new PlatformUserId("p1"));

            // Mismatched mapVersion rejected; matching mapVersion accepted.
            Assert.That(authority.SubmitClientPoseCoordinates(
                1u, 1, 5ul, authority.GateGeneration,
                PointerCoordinateSpace.World2D, PointerInputSourceKind.Mouse,
                2f, 3f, 0f, 1.0, out _, mapVersion: 3u), Is.EqualTo(PointerIngressResult.InvalidPayload));

            Assert.That(authority.SubmitClientPoseCoordinates(
                1u, 1, 5ul, authority.GateGeneration,
                PointerCoordinateSpace.World2D, PointerInputSourceKind.Mouse,
                2f, 3f, 0f, 1.0, out PointerPoseSample worldPose, mapVersion: 4u), Is.EqualTo(PointerIngressResult.Accepted));

            // Authority late Hide(1) after Pose(2) must NOT hide Pose(2).
            Assert.That(authority.SubmitClientPoseCoordinates(
                2u, 1, 5ul, authority.GateGeneration,
                PointerCoordinateSpace.World2D, PointerInputSourceKind.Mouse,
                4f, 5f, 0f, 1.1, out _, mapVersion: 4u), Is.EqualTo(PointerIngressResult.Accepted));

            PointerActionEvent lateHide1 = new PointerActionEvent(
                1u, 1, 5ul, authority.GateGeneration,
                PointerActionKind.Hide, PointerCoordinateSpace.World2D, PointerInputSourceKind.Mouse,
                0, 0, effectivePoseSequence: 1u);
            Assert.That(authority.SubmitClientAction(in lateHide1, 1.2, out _), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(authority.TryGetSeatState(1, out PointerBaselineEntry authState), Is.True);
            Assert.That(authState.IsHidden, Is.False);

            // Mirror: Hide(10) arrives, then stale pre-Hide Baseline(10, IsHidden=false) arrives -> must stay hidden!
            PointerPresenceMirror mirror = new PointerPresenceMirror();
            mirror.BeginSession(TestSession, 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: authority.GateGeneration);
            mirror.SetWorldBounds(authority.WorldBounds, PointerCoordinateSpace.World2D);

            PointerActionEvent hide10 = new PointerActionEvent(
                2u, 1, 5ul, authority.GateGeneration,
                PointerActionKind.Hide, PointerCoordinateSpace.NormalizedContentRect, PointerInputSourceKind.Touch,
                0, 0, effectivePoseSequence: 10u);
            Assert.That(mirror.ApplyAction(in hide10, 2.0), Is.True);

            PointerBaselineSnapshot preHideBaseline = new PointerBaselineSnapshot(
                TestSession, 1u, true, authority.GateGeneration, authority.WorldBounds,
                new PointerBaselineEntry[]
                {
                    new PointerBaselineEntry(1, 5ul, authority.GateGeneration, 10u, isHidden: false, hasPose: true, worldPose, 1u, "classic")
                });
            Assert.That(mirror.ApplyBaseline(in preHideBaseline, 2.1), Is.True);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView view), Is.True);
            Assert.That(view.IsVisible, Is.False, "Pre-Hide baseline of equal sequence must not un-hide seat.");
            Assert.That(view.StyleKey, Is.EqualTo("classic"));
        }

        [Test]
        public void Mirror_RejectsMismatchedMapVersionResetsBoundsAcrossSessionsAndRejectsStaleGateHide()
        {
            // 1. Stale Phase-1 Hide(GateGen=1) arriving in Phase-2 (GateGen=3) is rejected by BOTH Authority and Mirror.
            PointerPresenceAuthority authority = new PointerPresenceAuthority();
            authority.ConfigureSession(TestSession, 1u, SessionTopology.ListenHost, localSeatIndex: 0);
            authority.OnSeatBound(1, 10ul, new PlatformUserId("p1"));
            uint phase1Gate = authority.GateGeneration;

            uint disabledGate = authority.SetEnabled(false);
            uint phase2Gate = authority.SetEnabled(true);

            PointerPresenceMirror mirror = new PointerPresenceMirror();
            mirror.BeginSession(TestSession, 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: phase2Gate);

            PointerPoseSample phase2Pose = MakePose(5u, 1, 10ul, phase2Gate, 0.4f, 0.6f);
            Assert.That(authority.SubmitClientPose(in phase2Pose, 1.0, out PointerPoseSample authPose), Is.EqualTo(PointerIngressResult.Accepted));
            Assert.That(mirror.ApplyPose(in authPose, 1.0), Is.True);

            PointerActionEvent delayedPhase1Hide = new PointerActionEvent(
                actionSequence: 1u,
                seatIndex: 1,
                occupancyGeneration: 10ul,
                gateGeneration: phase1Gate,
                actionKind: PointerActionKind.Hide,
                coordinateSpace: PointerCoordinateSpace.NormalizedContentRect,
                inputSource: PointerInputSourceKind.Mouse,
                quantizedX: 0,
                quantizedY: 0,
                effectivePoseSequence: 5u);

            Assert.That(authority.SubmitClientAction(in delayedPhase1Hide, 1.1, out _), Is.EqualTo(PointerIngressResult.StaleGateGeneration));
            Assert.That(mirror.ApplyAction(in delayedPhase1Hide, 1.1), Is.False);
            Assert.That(mirror.TryGetSeatView(1, out PointerMirrorSeatView stillVisible), Is.True);
            Assert.That(stillVisible.IsVisible, Is.True, "Delayed Phase-1 Hide must never hide Phase-2 cursor.");

            // 2. Mirror validates MapVersion on World2D/World3D poses and actions, and resets _worldBounds on BeginSession.
            PointerWorldBounds mapV5 = PointerWorldBounds.Create2D(-100f, 100f, -100f, 100f, mapVersion: 5u);
            Assert.That(mirror.SetWorldBounds(mapV5, PointerCoordinateSpace.World2D), Is.True);

            PointerPoseSample wrongMapPose = new PointerPoseSample(
                6u, 1, 10ul, phase2Gate,
                PointerCoordinateSpace.World2D, PointerInputSourceKind.Mouse,
                32768, 32768, 0, 0u, mapVersion: 4u);
            Assert.That(mirror.ApplyPose(in wrongMapPose, 1.2), Is.False);

            PointerActionEvent wrongMapAction = new PointerActionEvent(
                2u, 1, 10ul, phase2Gate,
                PointerActionKind.Ping, PointerCoordinateSpace.World2D, PointerInputSourceKind.Mouse,
                32768, 32768, 0, 0, 0u, 0u, mapVersion: 4u);
            Assert.That(mirror.ApplyAction(in wrongMapAction, 1.2), Is.False);

            // Switch to new session with MapVersion=1 -> BeginSession must have cleared MapVersion=5 bounds!
            SessionId nextSession = new SessionId("sess-pointer-02");
            Assert.That(mirror.BeginSession(nextSession, 1u, localSeatIndex: 0, isEnabled: true, gateGeneration: 1u), Is.True);
            Assert.That(mirror.WorldBounds.MapVersion, Is.EqualTo(0u));

            PointerWorldBounds mapV1 = PointerWorldBounds.Create2D(0f, 50f, 0f, 50f, mapVersion: 1u);
            PointerBaselineSnapshot nextBaseline = new PointerBaselineSnapshot(
                nextSession, 1u, true, 1u, mapV1, Array.Empty<PointerBaselineEntry>());
            Assert.That(mirror.ApplyBaseline(in nextBaseline, 2.0), Is.True);
            Assert.That(mirror.WorldBounds, Is.EqualTo(mapV1));
        }

        [Test]
        public void SeatFocusRegistry_AuthoritativeMirrorRevisionsRejectStaleDeltasAndStaleBaselines()
        {
            SeatFocusRegistry mirror = new SeatFocusRegistry();
            mirror.BeginSession(TestSession, 3u);
            mirror.BindSeatForMirror(0, 10ul);
            mirror.BindSeatForMirror(1, 20ul);
            mirror.BindSeatForMirror(2, 30ul);

            // Live authoritative delta arrives at Revision=51 (Observer 1 -> Target 0).
            Assert.That(mirror.TryApplyAuthoritativeSetFocus(1, 20ul, 0, 10ul, authoritativeRevision: 51u, out SeatFocusLink link51), Is.True);
            Assert.That(mirror.Revision, Is.EqualTo(51u));
            Assert.That(link51.Revision, Is.EqualTo(51u));
            Assert.That(mirror.IsWatching(1, 0), Is.True);

            // Out-of-order stale baseline (Revision=50) MUST be rejected and preserve live focus!
            SeatFocusBaselineSnapshot staleBaseline = new SeatFocusBaselineSnapshot(
                TestSession,
                stateEpoch: 3u,
                revision: 50u,
                links: new[] { new SeatFocusLink(1, 20ul, 2, 30ul, 3u, 50u) });
            Assert.That(mirror.ApplyBaselineSnapshot(in staleBaseline), Is.False);
            Assert.That(mirror.Revision, Is.EqualTo(51u));
            Assert.That(mirror.IsWatching(1, 0), Is.True);
            Assert.That(mirror.IsWatching(1, 2), Is.False);

            // Stale delta (Revision=49) MUST be rejected.
            Assert.That(mirror.TryApplyAuthoritativeSetFocus(1, 20ul, 2, 30ul, authoritativeRevision: 49u, out _), Is.False);
            Assert.That(mirror.TryApplyAuthoritativeClearFocus(1, 20ul, authoritativeRevision: 51u), Is.False);
            Assert.That(mirror.IsWatching(1, 0), Is.True);

            // Newer baseline (Revision=52) IS accepted and replaces focus state cleanly.
            SeatFocusBaselineSnapshot newerBaseline = new SeatFocusBaselineSnapshot(
                TestSession,
                stateEpoch: 3u,
                revision: 52u,
                links: new[] { new SeatFocusLink(1, 20ul, 2, 30ul, 3u, 52u) });
            Assert.That(mirror.ApplyBaselineSnapshot(in newerBaseline), Is.True);
            Assert.That(mirror.Revision, Is.EqualTo(52u));
            Assert.That(mirror.IsWatching(1, 2), Is.True);
            Assert.That(mirror.IsWatching(1, 0), Is.False);

            // Authoritative clear advances revision even when observer had no active link, blocking older baselines.
            Assert.That(mirror.TryApplyAuthoritativeClearFocus(0, 10ul, authoritativeRevision: 55u), Is.True);
            Assert.That(mirror.Revision, Is.EqualTo(55u));
            SeatFocusBaselineSnapshot olderThanClear = new SeatFocusBaselineSnapshot(
                TestSession,
                stateEpoch: 3u,
                revision: 54u,
                links: new[] { new SeatFocusLink(0, 10ul, 2, 30ul, 3u, 54u) });
            Assert.That(mirror.ApplyBaselineSnapshot(in olderThanClear), Is.False);
            Assert.That(mirror.IsWatching(0, 2), Is.False);
        }

        private static PointerPoseSample MakePose(
            uint seq,
            byte seat,
            ulong occGen,
            uint gateGen,
            float nx,
            float ny,
            PointerInputSourceKind src = PointerInputSourceKind.Mouse)
        {
            Assert.That(PointerQuantizer.TryQuantizeNormalized(nx, out ushort qx), Is.True);
            Assert.That(PointerQuantizer.TryQuantizeNormalized(ny, out ushort qy), Is.True);
            return new PointerPoseSample(
                seq,
                seat,
                occGen,
                gateGen,
                PointerCoordinateSpace.NormalizedContentRect,
                src,
                qx,
                qy);
        }
    }
}
