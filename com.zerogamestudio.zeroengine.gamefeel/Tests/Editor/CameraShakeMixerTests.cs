using System;
using NUnit.Framework;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class CameraShakeMixerTests
    {
        private static CameraShakeSpec StandardSpec(
            float amplitude = 0.008f,
            float frequency = 28f,
            float sustain = 0.08f,
            float decay = 0.12f,
            CameraShakeAxes axes = CameraShakeAxes.XY,
            CameraShakeStackingMode stacking = CameraShakeStackingMode.Additive,
            float maxLayerAmplitude = 0f,
            float rollDegreesPerUnit = 0f,
            int decayCurveId = -1,
            CameraShakeDecaySampler decaySampler = null) =>
            new(amplitude, frequency, sustain, decay, axes, stacking, maxLayerAmplitude, rollDegreesPerUnit,
                CameraShakeSpec.DefaultDirectionalWeight, decayCurveId, decaySampler);

        private static float Magnitude(CameraShakeSample s) =>
            (float)Math.Sqrt((double)s.OffsetX * s.OffsetX + (double)s.OffsetY * s.OffsetY);

        [Test]
        public void SameConfig_HitMatchesOrExceedsSwing_AndOrderIsCommutative()
        {
            var spec = StandardSpec(amplitude: 0.008f);

            var swingOnly = new CameraShakeMixer();
            swingOnly.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Action, CameraShakeRole.Normal, 1f, 0f, 1.0f, seed: 101u));
            var swingSample0 = swingOnly.Sample();

            var hitOnly = new CameraShakeMixer();
            hitOnly.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 101u,
                feedbackKey: new FeedbackKey(1, 1)));
            var hitSample0 = hitOnly.Sample();

            Assert.That(Magnitude(hitSample0), Is.GreaterThan(Magnitude(swingSample0)));

            // Same-frame Hit->Swing vs Swing->Hit must produce identical outputs across frames.
            var hitThenSwing = new CameraShakeMixer();
            hitThenSwing.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 202u,
                feedbackKey: new FeedbackKey(1, 1)));
            hitThenSwing.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Action, CameraShakeRole.Normal, 1f, 0f, 1.0f, seed: 303u));

            var swingThenHit = new CameraShakeMixer();
            swingThenHit.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Action, CameraShakeRole.Normal, 1f, 0f, 1.0f, seed: 303u));
            swingThenHit.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 202u,
                feedbackKey: new FeedbackKey(1, 1)));

            for (int f = 0; f < 10; f++)
            {
                var a = hitThenSwing.Sample();
                var b = swingThenHit.Sample();
                Assert.That(a.OffsetX, Is.EqualTo(b.OffsetX).Within(1e-6f));
                Assert.That(a.OffsetY, Is.EqualTo(b.OffsetY).Within(1e-6f));
                Assert.That(a.RollDegrees, Is.EqualTo(b.RollDegrees).Within(1e-6f));
                hitThenSwing.Advance(1f / 60f);
                swingThenHit.Advance(1f / 60f);
            }
        }

        [Test]
        public void OppositeDirectionSwing_CannotCancelPrimaryImpactOnset()
        {
            var spec = StandardSpec(amplitude: 0.008f, frequency: 18f);

            var hitAlone = new CameraShakeMixer();
            hitAlone.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 55u,
                feedbackKey: new FeedbackKey(2, 1)));
            float hitAloneMag = Magnitude(hitAlone.Sample());

            var opposed = new CameraShakeMixer();
            opposed.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Action, CameraShakeRole.Normal, -1f, 0f, 1.0f, seed: 77u));
            opposed.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 55u,
                feedbackKey: new FeedbackKey(2, 1)));
            float opposedMag = Magnitude(opposed.Sample());

            Assert.That(opposedMag, Is.GreaterThanOrEqualTo(hitAloneMag - 1e-6f));
        }

        [Test]
        public void ActionLayerReplace_NeverCancelsImpactOrOwnedPresentation()
        {
            var mixer = new CameraShakeMixer();
            var impactSpec = StandardSpec(amplitude: 0.009f);
            var ownedSpec = StandardSpec(amplitude: 0.005f, sustain: 0.5f, decay: 0.2f);
            var replaceSwingSpec = StandardSpec(amplitude: 0.006f, stacking: CameraShakeStackingMode.Replace);

            var impactHandle = mixer.Submit(new CameraShakeRequest(impactSpec, CameraShakeLayer.Impact, CameraShakeRole.Normal,
                1f, 0f, 1.2f, feedbackKey: new FeedbackKey(10, 1)));
            var ownedHandle = mixer.Submit(new CameraShakeRequest(ownedSpec, CameraShakeLayer.Presentation, CameraShakeRole.Owned, 0f, 1f, 1f));
            var swingHandle = mixer.Submit(new CameraShakeRequest(replaceSwingSpec, CameraShakeLayer.Action, CameraShakeRole.Normal, 1f, 0f, 1f));

            Assert.That(mixer.IsPlaying(impactHandle), Is.True);
            Assert.That(mixer.IsPlaying(ownedHandle), Is.True);
            Assert.That(mixer.IsPlaying(swingHandle), Is.True);
        }

        [Test]
        public void GroupedImpact_ExplicitBeatsFallbackInBothOrders_AndMultiTargetDoesNotExplode()
        {
            var key = new FeedbackKey(42, 7);
            var fallbackSpec = StandardSpec(amplitude: 0.004f);
            var explicitSpec = StandardSpec(amplitude: 0.010f);

            // Order 1: Explicit then Fallback -> Fallback rejected.
            var m1 = new CameraShakeMixer();
            var h1 = m1.Submit(new CameraShakeRequest(explicitSpec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 9u, feedbackKey: key));
            var hFallbackRejected = m1.Submit(new CameraShakeRequest(fallbackSpec, CameraShakeLayer.Impact, CameraShakeRole.Fallback, -1f, 0f, 1.05f, seed: 10u, feedbackKey: key));
            Assert.That(h1.IsValid, Is.True);
            Assert.That(hFallbackRejected.IsValid, Is.False);

            // Order 2: Fallback then Explicit -> Fallback promoted in place with bumped generation so
            // stale fallback handle cannot cancel the promoted explicit impact.
            var m2 = new CameraShakeMixer();
            var hFallback = m2.Submit(new CameraShakeRequest(fallbackSpec, CameraShakeLayer.Impact, CameraShakeRole.Fallback, -1f, 0f, 1.05f, seed: 10u, feedbackKey: key));
            var hPromoted = m2.Submit(new CameraShakeRequest(explicitSpec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, seed: 9u, feedbackKey: key));
            Assert.That(hPromoted.Slot, Is.EqualTo(hFallback.Slot));
            Assert.That(hPromoted.Generation, Is.Not.EqualTo(hFallback.Generation));
            Assert.That(m2.Cancel(hFallback), Is.False, "Old fallback handle must not cancel promoted explicit impact.");
            Assert.That(m2.IsPlaying(hPromoted), Is.True);
            Assert.That(m2.Sample(), Is.EqualTo(m1.Sample()));

            // 20 extra hits on the same pulse do not multiply slots or explode past SoftCompress cap.
            for (int i = 0; i < 20; i++)
            {
                var extra = m1.Submit(new CameraShakeRequest(explicitSpec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.2f, feedbackKey: key));
                Assert.That(extra, Is.EqualTo(h1));
            }
            Assert.That(m1.ActiveCount, Is.EqualTo(1));
            Assert.That(Magnitude(m1.Sample()), Is.LessThan(m1.Policy.MaxViewportOffset));
        }

        [Test]
        public void GroupedImpact_StrongerKeyHitUpgradesPeakWithoutRestartingElapsed()
        {
            var mixer = new CameraShakeMixer();
            var key = new FeedbackKey(77, 1);
            var spec = StandardSpec(amplitude: 0.006f, sustain: 0.05f, decay: 0.10f);

            var h = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.0f, seed: 1u, feedbackKey: key));
            mixer.Advance(0.06f);
            float beforeMag = Magnitude(mixer.Sample());

            var upgraded = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1.56f, seed: 1u, feedbackKey: key));
            Assert.That(upgraded, Is.EqualTo(h));
            float afterMag = Magnitude(mixer.Sample());
            Assert.That(afterMag, Is.GreaterThan(beforeMag));

            // Original total duration is 0.15s; advancing another 0.10s (total 0.16s) must finish the group.
            mixer.Advance(0.10f);
            Assert.That(mixer.IsPlaying(h), Is.False);

            // Finished group cannot resurrect during retention.
            var late = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 2.0f, feedbackKey: key));
            Assert.That(late.IsValid, Is.False);
        }

        [Test]
        public void StaleAndPostResetHandles_CannotCancelNewEvents()
        {
            var policy = new CameraShakeMixerPolicy(impactCapacity: 1, actionCapacity: 1, presentationCapacity: 1);
            var mixer = new CameraShakeMixer(policy);
            var spec = StandardSpec(amplitude: 0.008f, sustain: 0.1f, decay: 0.1f);

            var h1 = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Presentation, CameraShakeRole.Owned));
            Assert.That(mixer.Cancel(h1), Is.True);
            Assert.That(mixer.Cancel(h1), Is.False); // idempotent

            var h2 = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Presentation, CameraShakeRole.Owned));
            Assert.That(h2.Slot, Is.EqualTo(h1.Slot));
            Assert.That(h2.Generation, Is.Not.EqualTo(h1.Generation));
            Assert.That(mixer.Cancel(h1), Is.False);
            Assert.That(mixer.IsPlaying(h2), Is.True);

            mixer.Reset();
            Assert.That(mixer.IsPlaying(h2), Is.False);
            var h3 = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Presentation, CameraShakeRole.Owned));
            Assert.That(mixer.Cancel(h2), Is.False);
            Assert.That(mixer.IsPlaying(h3), Is.True);
        }

        [Test]
        public void PauseMutesImmediatelyAndBlendsOnResume_HitStopKeepsInitialOnsetThenDamps()
        {
            var mixer = new CameraShakeMixer();
            var spec = StandardSpec(amplitude: 0.010f, sustain: 0.10f, decay: 0.10f);
            var h = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1f, seed: 3u));

            Assert.That(Magnitude(mixer.Sample()), Is.GreaterThan(0f));

            // Pause freezes clock and immediately zeroes output; non-Owned submits rejected while paused.
            mixer.Advance(0.5f, paused: true);
            Assert.That(mixer.Sample(), Is.EqualTo(CameraShakeSample.Zero));
            Assert.That(mixer.IsPlaying(h), Is.True);
            var blocked = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Action, CameraShakeRole.Normal));
            Assert.That(blocked.IsValid, Is.False);

            // Resume blends smoothly over 30ms.
            mixer.Advance(0.015f, paused: false);
            float halfBlend = Magnitude(mixer.Sample());
            Assert.That(halfBlend, Is.GreaterThan(0f));
            mixer.Advance(0.015f, paused: false);
            Assert.That(mixer.IsPlaying(h), Is.True);

            // HitStop keeps full speed for first 30ms then damps to 0.35x.
            var hs = new CameraShakeMixer();
            var hsHandle = hs.Submit(new CameraShakeRequest(
                StandardSpec(amplitude: 0.010f, sustain: 0.04f, decay: 0.06f),
                CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, 1f, seed: 7u));
            hs.Advance(0.03f, paused: false, isHitStopActive: true); // full 0.03s elapsed
            hs.Advance(0.10f, paused: false, isHitStopActive: true); // damped: +0.035s -> total 0.065s < 0.10s
            Assert.That(hs.IsPlaying(hsHandle), Is.True);
            hs.Advance(0.20f, paused: false, isHitStopActive: true); // +0.07s -> total 0.135s >= 0.10s
            Assert.That(hs.IsPlaying(hsHandle), Is.False);
        }

        [Test]
        public void AxesFiltering_CustomCurveLut_AndSoftCompressionBoundsHold()
        {
            var curves = new CameraShakeCurveTable();
            int flatHalf = curves.Register(new[] { 0.5f, 0.5f });
            var mixer = new CameraShakeMixer(curveTable: curves);

            mixer.Submit(new CameraShakeRequest(
                StandardSpec(amplitude: 0.01f, axes: CameraShakeAxes.X, sustain: 0f, decay: 0.2f, decayCurveId: flatHalf),
                CameraShakeLayer.Action, directionX: 0.6f, directionY: 0.8f, seed: 11u));
            mixer.Advance(0.1f);
            var sX = mixer.Sample();
            Assert.That(sX.OffsetY, Is.Zero);
            Assert.That(sX.RollDegrees, Is.Zero);
            Assert.That(Math.Abs(sX.OffsetX), Is.GreaterThan(0f));

            mixer.Reset();
            mixer.Submit(new CameraShakeRequest(
                StandardSpec(amplitude: 0.01f, axes: CameraShakeAxes.Y, sustain: 0.1f, decay: 0.1f),
                CameraShakeLayer.Action, directionX: 0.6f, directionY: 0.8f, seed: 11u));
            var sY = mixer.Sample();
            Assert.That(sY.OffsetX, Is.Zero);
            Assert.That(sY.RollDegrees, Is.Zero);
            Assert.That(Math.Abs(sY.OffsetY), Is.GreaterThan(0f));

            // Extreme burst (16 simultaneous huge shakes) stays bounded at or below MaxViewportOffset & MaxRollDegrees.
            mixer.Reset();
            var huge = StandardSpec(amplitude: 5f, axes: CameraShakeAxes.XYRoll, rollDegreesPerUnit: 80f);
            for (int i = 0; i < 16; i++)
                mixer.Submit(new CameraShakeRequest(huge, CameraShakeLayer.Impact, directionX: 1f, directionY: 0.5f, seed: (uint)(i + 1)));

            var clamped = mixer.Sample();
            Assert.That(Magnitude(clamped), Is.LessThanOrEqualTo(mixer.Policy.MaxViewportOffset + 1e-6f));
            Assert.That(Math.Abs(clamped.RollDegrees), Is.LessThanOrEqualTo(mixer.Policy.MaxRollDegrees + 1e-6f));
            Assert.That(Magnitude(clamped), Is.GreaterThan(mixer.Policy.MaxViewportOffset * 0.9f));
        }

        [Test]
        public void PreserveFreshOnset_KeepsFrameZeroKickWhenAdvancingSameFrame()
        {
            var mixer = new CameraShakeMixer();
            var spec = StandardSpec(amplitude: 0.008f, frequency: 28f, sustain: 0.05f, decay: 0.10f);
            mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 42u));
            var raw0 = mixer.Sample();

            mixer.Advance(1f / 30f, preserveFreshOnset: true);
            var renderedFrame0 = mixer.Sample();
            Assert.That(renderedFrame0, Is.EqualTo(raw0));
            Assert.That(renderedFrame0.OffsetX, Is.GreaterThan(0f));

            // Next frame advances normally.
            mixer.Advance(1f / 30f, preserveFreshOnset: true);
            var renderedFrame1 = mixer.Sample();
            Assert.That(renderedFrame1, Is.Not.EqualTo(raw0));
        }

        [Test]
        public void CameraShakeCue_ValidatesPayloadAndEquality()
        {
            var valid = new CameraShakeCue("Weapon/Spear/hit/0", 12u, 999u, CameraShakeLayer.Impact, CameraShakeRole.Normal,
                1f, 2f, 0f, 1f, 0f, 0f, new FeedbackKey(4, 1), CameraShakeCueFlags.Combat | CameraShakeCueFlags.KeyHit);
            Assert.That(valid.IsValid, Is.True);

            var invalidNaN = new CameraShakeCue("Weapon/Spear/hit/0", 12u, 999u, CameraShakeLayer.Impact, CameraShakeRole.Normal,
                float.NaN, 0f, 0f, 1f, 0f, 0f);
            Assert.That(invalidNaN.IsValid, Is.False);

            var invalidEmpty = new CameraShakeCue("", 12u, 999u, CameraShakeLayer.Impact, CameraShakeRole.Normal,
                0f, 0f, 0f, 1f, 0f, 0f);
            Assert.That(invalidEmpty.IsValid, Is.False);
        }

        [Test]
        public void UnkeyedFallbackYieldsToExplicitImpact_AndExplicitRetiresUnkeyedFallback()
        {
            var mixer = new CameraShakeMixer();
            var fallbackSpec = StandardSpec(amplitude: 0.005f, sustain: 0.1f, decay: 0.1f);
            var explicitSpec = StandardSpec(amplitude: 0.008f, sustain: 0.1f, decay: 0.1f);

            var fb1 = mixer.Submit(new CameraShakeRequest(fallbackSpec, CameraShakeLayer.Impact, CameraShakeRole.Fallback));
            Assert.That(fb1.IsValid, Is.True);

            var exp1 = mixer.Submit(new CameraShakeRequest(explicitSpec, CameraShakeLayer.Impact, CameraShakeRole.Normal));
            Assert.That(exp1.IsValid, Is.True);
            Assert.That(mixer.IsPlaying(fb1), Is.False, "Unkeyed fallback should retire when explicit impact arrives.");
            Assert.That(mixer.ActiveCount, Is.EqualTo(1));

            var fb2 = mixer.Submit(new CameraShakeRequest(fallbackSpec, CameraShakeLayer.Impact, CameraShakeRole.Fallback));
            Assert.That(fb2.IsValid, Is.False, "Unkeyed fallback must yield while an explicit impact is active.");
            Assert.That(mixer.ActiveCount, Is.EqualTo(1));
        }

        [Test]
        public void DuplicateGroupContacts_DoNotExtendRetentionDeadline()
        {
            var policy = new CameraShakeMixerPolicy(groupRetentionSeconds: 0.5d);
            var mixer = new CameraShakeMixer(policy);
            var key = new FeedbackKey(77, 1);
            var spec = StandardSpec(amplitude: 0.006f, sustain: 0.1f, decay: 0.1f);

            var h1 = mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, feedbackKey: key));
            Assert.That(h1.IsValid, Is.True);

            // Duplicate contact at 0.15s must not push retention past initial 0.5s window.
            mixer.Advance(0.15f);
            mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, feedbackKey: key));

            // Finish slot (total 0.2s) and advance to 0.45s (still within initial 0.5s retention -> blocked).
            mixer.Advance(0.30f);
            Assert.That(mixer.IsPlaying(h1), Is.False);
            Assert.That(mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, feedbackKey: key)).IsValid, Is.False);

            // Advance past initial 0.5s retention (0.55s total, < 0.15 + 0.5 = 0.65s) -> key may play again.
            mixer.Advance(0.10f);
            Assert.That(mixer.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, CameraShakeRole.Normal, feedbackKey: key)).IsValid, Is.True);
        }

        [Test]
        public void ReviewRegressions_PolicyDefault_ZeroSustainCurve_LateShortPromotion_OrderIndependentKeyedFallback_AndZeroGC()
        {
            // 1) new CameraShakeMixerPolicy() / default must normalize to usable Default capacities.
            var defaultMixer = new CameraShakeMixer(new CameraShakeMixerPolicy());
            Assert.That(defaultMixer.Policy.ImpactCapacity, Is.EqualTo(CameraShakeMixerPolicy.Default.ImpactCapacity));
            Assert.That(defaultMixer.Submit(new CameraShakeRequest(StandardSpec(), CameraShakeLayer.Impact)).IsValid, Is.True);

            // 2) SustainSeconds == 0 evaluates custom DecaySampler(0) on frame 0 instead of jumping to 1.0.
            var fadeInSpec = new CameraShakeSpec(0.01f, 20f, sustainSeconds: 0f, decaySeconds: 0.2f,
                decaySampler: u => u <= 0.01f ? 0.2f : 1f - u);
            var curveMixer = new CameraShakeMixer();
            curveMixer.Submit(new CameraShakeRequest(fadeInSpec, CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 7u));
            var s0 = curveMixer.Sample();
            Assert.That(Magnitude(s0), Is.LessThan(0.004f));

            // 3) Late promotion to a shorter explicit spec already past its TotalDuration retires cleanly.
            var shortPromoMixer = new CameraShakeMixer();
            var promoKey = new FeedbackKey(33, 1);
            var hFb = shortPromoMixer.Submit(new CameraShakeRequest(
                StandardSpec(amplitude: 0.005f, sustain: 0.1f, decay: 0.1f),
                CameraShakeLayer.Impact, CameraShakeRole.Fallback, directionX: 1f, directionY: 0f, feedbackKey: promoKey));
            shortPromoMixer.Advance(0.12f);
            var hShort = shortPromoMixer.Submit(new CameraShakeRequest(
                StandardSpec(amplitude: 0.01f, sustain: 0.04f, decay: 0.04f),
                CameraShakeLayer.Impact, CameraShakeRole.Normal, directionX: 1f, directionY: 0f, feedbackKey: promoKey));
            Assert.That(hShort.IsValid, Is.False);
            Assert.That(shortPromoMixer.IsPlaying(hFb), Is.False);
            Assert.That(shortPromoMixer.Sample().IsZero, Is.True);

            // 4) Unkeyed fallback + keyed normal yields same single-slot result regardless of order.
            var keyedNormal = new CameraShakeRequest(StandardSpec(0.009f), CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, seed: 5u, feedbackKey: new FeedbackKey(88, 1));
            var unkeyedFb = new CameraShakeRequest(StandardSpec(0.005f), CameraShakeLayer.Impact, CameraShakeRole.Fallback, -1f, 0f, seed: 6u);
            var mA = new CameraShakeMixer();
            mA.Submit(in unkeyedFb);
            mA.Submit(in keyedNormal);
            var mB = new CameraShakeMixer();
            mB.Submit(in keyedNormal);
            mB.Submit(in unkeyedFb);
            Assert.That(mA.ActiveCount, Is.EqualTo(1));
            Assert.That(mB.ActiveCount, Is.EqualTo(1));
            Assert.That(mA.Sample(), Is.EqualTo(mB.Sample()));

            // 5) CameraShakeCue rejects unknown enum values / flags and validates Stop action & IntensityScale.
            var badLayer = new CameraShakeCue("k", 1u, 1u, (CameraShakeLayer)99, CameraShakeRole.Normal, 0f, 0f, 0f, 1f, 0f, 0f);
            var badFlags = new CameraShakeCue("k", 1u, 1u, CameraShakeLayer.Impact, CameraShakeRole.Normal, 0f, 0f, 0f, 1f, 0f, 0f, flags: (CameraShakeCueFlags)0x80);
            var stopCue = new CameraShakeCue("", 12u, 0u, CameraShakeLayer.Impact, CameraShakeRole.Normal, 0f, 0f, 0f, 0f, 0f, 0f, action: CameraShakeCueAction.Stop);
            var upgradeNoTarget = new CameraShakeCue("k", 0u, 0u, CameraShakeLayer.Impact, CameraShakeRole.Normal, 0f, 0f, 0f, 1f, 0f, 0f, action: CameraShakeCueAction.Upgrade);
            var upgradeWithTarget = new CameraShakeCue("k", 12u, 0u, CameraShakeLayer.Impact, CameraShakeRole.Normal, 0f, 0f, 0f, 1f, 0f, 0f, action: CameraShakeCueAction.Upgrade);
            var negScale = new CameraShakeCue("k", 1u, 1u, CameraShakeLayer.Impact, CameraShakeRole.Normal, 0f, 0f, 0f, 1f, 0f, 0f, intensityScale: -1f);
            Assert.That(badLayer.IsValid, Is.False);
            Assert.That(badFlags.IsValid, Is.False);
            Assert.That(stopCue.IsValid, Is.True);
            Assert.That(upgradeNoTarget.IsValid, Is.False);
            Assert.That(upgradeWithTarget.IsValid, Is.True);
            Assert.That(negScale.IsValid, Is.False);

            // 5b) Rejected KeepStrongest explicit impact must NOT cancel existing unkeyed fallback.
            var rejMixer = new CameraShakeMixer();
            var hUnkeyedFb = rejMixer.Submit(new CameraShakeRequest(StandardSpec(0.004f), CameraShakeLayer.Impact, CameraShakeRole.Fallback, 1f, 0f));
            var hStrongKeyedFb = rejMixer.Submit(new CameraShakeRequest(StandardSpec(0.012f), CameraShakeLayer.Impact, CameraShakeRole.Fallback, 1f, 0f, feedbackKey: new FeedbackKey(50, 1)));
            var hWeakKeepStrongest = rejMixer.Submit(new CameraShakeRequest(
                StandardSpec(0.006f, stacking: CameraShakeStackingMode.KeepStrongest),
                CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f, feedbackKey: new FeedbackKey(51, 1)));
            Assert.That(hWeakKeepStrongest.IsValid, Is.False);
            Assert.That(rejMixer.IsPlaying(hUnkeyedFb), Is.True, "Rejected KeepStrongest must not cancel live unkeyed fallback.");
            Assert.That(rejMixer.IsPlaying(hStrongKeyedFb), Is.True);

            // 6) Warmed hot path allocates 0 bytes (no Enum.IsDefined boxing).
            var gcMixer = new CameraShakeMixer();
            var gcSpec = StandardSpec(0.008f, 24f, 0.05f, 0.05f);
            for (int i = 0; i < 4; i++)
            {
                gcMixer.Submit(new CameraShakeRequest(gcSpec, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f));
                gcMixer.Advance(0.016f);
                _ = gcMixer.Sample();
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
            {
                var s = new CameraShakeSpec(0.008f, 24f, 0.05f, 0.05f, CameraShakeAxes.XY, CameraShakeStackingMode.Additive);
                var r = new CameraShakeRequest(s, CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f);
                gcMixer.Submit(in r);
                gcMixer.Advance(0.016f);
                _ = gcMixer.Sample();
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero, "Hot-path Spec/Request/Submit/Advance/Sample must be allocation-free.");
        }
    }
}
