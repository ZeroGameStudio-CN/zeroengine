using System;
using NUnit.Framework;
using UnityEngine;
using UnityEditor;
using ZeroEngine.Render.Urp.Cutaway;

namespace ZeroEngine.Render.Tests
{
    public sealed class ThresholdExposureTests
    {
        [TestCase(24, 3.12f)]
        [TestCase(30, 5.28f)]
        [TestCase(60, 3.12f)]
        [TestCase(120, 5.28f)]
        public void EveryChangeIsAtTheCrestAndNeverDependsOnFrameRate(int rate, float speed)
        {
            var view = new ThresholdExposure();
            float dt = 1f / rate;
            float dark = 0, bright = 0;
            for (int step = 0; step < rate * 4; step++)
            {
                bool enter = step > rate/2 && step < rate*2;
                bool old = view.Inside;
                view.Advance(enter, .9f, .32f, speed, dt);
                if (view.Changed)
                {
                    Assert.AreEqual(1f, view.Weight);
                    Assert.AreEqual(1f, view.Compression);
                    Assert.AreNotEqual(old, view.Inside);
                }
                else Assert.AreEqual(old, view.Inside);
                if (step < rate*2) dark = Mathf.Min(dark, view.Exposure);
                else bright = Mathf.Max(bright, view.Exposure);
            }
            Assert.AreEqual(2, view.Cuts);
            Assert.Less(dark, -2f);
            Assert.Greater(bright, .9f);
            Assert.False(view.Inside);
            Assert.False(view.Switching);
            Assert.Zero(view.Weight);
        }

        [Test]
        public void LookingThroughTheDoorDoesNotChangeThePicture()
        {
            var view = new ThresholdExposure();
            for (int n = 0; n < 300; n++) view.Advance(false, .92f, .54f, n % 5, 1 / 30f);
            Assert.False(view.Switching);
            Assert.AreEqual(0, view.Cuts);
            Assert.Zero(view.Exposure);
            Assert.Zero(view.Compression);
        }

        [Test]
        public void WithdrawBeforeTheSeamCancelsTheCut()
        {
            var view = new ThresholdExposure();
            view.Advance(true, .816f, .372f, 2.8f, .093f);
            float before = view.Weight;
            Assert.Greater(before, 0);
            view.Advance(false, .816f, .372f, 2.8f, .021f);
            Assert.Less(view.Weight, before);
            for (int i=0; i<10; i++) view.Advance(false, .816f, .372f, 3, .03f);
            Assert.False(view.Inside);
            Assert.False(view.Switching);
            Assert.Zero(view.Cuts);
        }

        [Test]
        public void ChangingSunDuringCrossingDoesNotFlipTheSameAdaptation()
        {
            var view = new ThresholdExposure();
            view.Advance(true, .17f, .58f, 3, .097f);
            Assert.True(view.Highlight);
            view.Advance(true, .98f, .21f, 3, .21f);
            Assert.True(view.Inside);
            Assert.True(view.Highlight);
            Assert.True(view.Changed);
            view.Advance(true, .98f, .21f, 3, .8f);
            view.Advance(false, .1f, .67f, 3, .32f);
            Assert.False(view.Highlight);
            Assert.Less(view.Exposure, 0);
        }

        [Test]
        public void HitchesAndReversalAfterTheSeamAreCovered()
        {
            var view = new ThresholdExposure();
            view.Advance(true, .9f, .25f, 0, 1.3f);
            Assert.True(view.Changed);
            Assert.AreEqual(1f, view.Compression);
            view.Advance(true, .9f, .25f, 0, .08f);
            Assert.False(view.Changed);
            float w = view.Weight;
            view.Advance(false, .9f, .25f, 0, .018f);
            Assert.Greater(view.Weight, w);
            Assert.Less(view.Exposure, 0);
            view.Advance(false, .9f, .25f, 0, .55f);
            Assert.True(view.Changed);
            Assert.AreEqual(1, view.Compression);
            Assert.False(view.Inside);
        }

        [Test]
        public void InvalidTimeDoesNotMutateACrossing()
        {
            var view = new ThresholdExposure();
            view.Advance(true, .82f, .3f, 5.2f, .073f);
            float w = view.Weight;
            Assert.Throws<ArgumentOutOfRangeException>(() => view.Advance(false, .2f, .4f, 3, -1));
            Assert.Throws<ArgumentException>(() => view.Advance(false, .2f, float.NaN, 3, .1f));
            view.Advance(false, 1, 0, 0, 0);
            Assert.AreEqual(w, view.Weight);
        }

        [TestCase(1.77778f)]
        [TestCase(2.38f)]
        [TestCase(1.3333f)]
        public void BothEndsOfTheActorMatchAtTheCameraChange(float aspect)
        {
            var framing = new ThresholdFraming();
            var foot = new Vector3(1, .06f, 1.342f);
            var street = new Vector3(-.76f, 3.06f, -10.37f);
            var shop = new Vector3(.43f, 5.9f, -7.947f);
            var goal = new Vector3(.25f, 1.39f, 2.11f);
            var aim = goal;
            Vector2 Project(Vector3 p, Vector3 from, Vector3 target, float fov)
            {
                var q = Quaternion.Inverse(Quaternion.LookRotation(target - from)) * (p - from);
                return new Vector2(q.x / aspect, q.y) / (q.z * 2 * Mathf.Tan(Mathf.Deg2Rad * fov / 2));
            }
            framing.Compose(false, foot, 1.83f, 34.66f, aspect, .033f, ref street, ref aim);
            var feet = Project(foot, street, aim, 34.66f);
            var oldHeight = Project(foot + 1.83f * Vector3.up, street, aim, 34.66f).y - feet.y;
            var original = shop;
            var target = goal;
            framing.Compose(true, foot, 1.83f, 36.48f, aspect, .033f, ref shop, ref target);
            Assert.AreEqual(1, framing.Matches);
            Assert.Less(Vector2.Distance(feet, Project(foot, shop, target, 36.48f)), .00001f);
            var height = Project(foot + 1.83f * Vector3.up, shop, target, 36.48f).y - feet.y;
            Assert.AreEqual(oldHeight, height, .00001f);
            shop = original;
            target = goal;
            framing.Compose(false, foot, 1.83f, 36.48f, aspect, .55f, ref shop, ref target);
            Assert.AreEqual(original, shop);
            Assert.AreEqual(goal, target);
        }

        [Test]
        public void InvalidLensAndUnframedActorCannotMoveTheCamera()
        {
            var frame = new ThresholdFraming();
            var eye = Vector3.zero;
            var aim = Vector3.forward;
            frame.Compose(false, -Vector3.forward, 1.8f, 42, 1.77f, .016f, ref eye, ref aim);
            frame.Compose(true, Vector3.forward, 1.8f, 42, 1.77f, .016f, ref eye, ref aim);
            Assert.Zero(frame.Matches);
            Assert.AreEqual(Vector3.zero, eye);
            Assert.Throws<ArgumentOutOfRangeException>(() => frame.Compose(true, Vector3.zero, 1, 0,
                1.77f, .016f, ref eye, ref aim));
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(144)]
        public void AToeAcrossTheSillDoesNotPulseAndStandingStillEventuallyEnters(int hz)
        {
            float dt = 1f / hz;
            var view = new ThresholdExposure();
            for (int i = 0; i < hz; i++)
            {
                float f = i * dt;
                view.Approach(f < .33f, false, f < .33f ? .246f : -.29f, .9f, .4f,
                    f < .2f ? 3.1f : -3.1f, dt);
                Assert.IsFalse(view.Switching);
            }
            for (int i = 0; i < hz; i++) view.Approach(true, false, .238f, .9f, .4f, 0, dt);
            Assert.IsTrue(view.Inside);
            Assert.AreEqual(1, view.Cuts);
            view.Approach(false, false, -.203f, .9f, .4f, -2.8f, dt);
            Assert.False(view.Switching);
            Assert.True(view.Requested);
            for (int i = 0; i < hz; i++) view.Approach(false, false, -.38f, .9f, .4f, 0, dt);
            Assert.False(view.Inside);
            Assert.AreEqual(2, view.Cuts);
        }

        [Test]
        public void ReversingInTheJambCancelsAnUnfinishedCameraChange()
        {
            var view = new ThresholdExposure();
            for (int i = 0; i < 4; i++) view.Approach(true, false, .706f + i * .04f, .8f, .36f, 3.1f, .024f);
            Assert.True(view.Requested);
            for (int i = 0; i < 9; i++) view.Approach(true, false, .592f - i * .071f, .8f, .36f, -3.1f, .024f);
            Assert.False(view.Requested);
            Assert.False(view.Switching);
            Assert.Zero(view.Cuts);
        }

        [Test]
        public void AMapDoesNotConsumeTheActualInteriorOccupancy()
        {
            var view = new ThresholdExposure();
            for (int i = 0; i < 100; i++) view.Approach(true, false, 2f, .4f, .8f, 0, .016f);
            Assert.True(view.Inside);
            for (int i = 0; i < 100; i++) view.Approach(true, true, 2f, .4f, .8f, 0, .016f);
            Assert.False(view.Inside);
            for (int i = 0; i < 100; i++) view.Approach(true, false, 2f, .4f, .8f, 0, .016f);
            Assert.True(view.Inside);
            Assert.AreEqual(3, view.Cuts);
        }

        [Test]
        public void BriefStopInTheShadowOfTheLintelDoesNotBeginAFlash()
        {
            var view = new ThresholdExposure();
            for (int i = 0; i < 4; i++) view.Approach(true, false, .29f+i*.1f, .8f, .36f, 3.12f, 1f/30);
            for (int i = 0; i < 3; i++) view.Approach(true, false, .62f, .8f, .36f, 0, 1f/30);
            Assert.IsFalse(view.Switching);
            view.Approach(false, false, -.21f, .8f, .36f, -3.12f, 1f/30);
            Assert.Zero(view.Weight);
            Assert.Throws<ArgumentOutOfRangeException>(() => new ThresholdExposure(0f));
            Assert.Throws<ArgumentOutOfRangeException>(() => new ThresholdExposure(.3f, float.NaN));
        }

        [Test]
        public void OpticalShaderContainsBothPasses()
        {
            var shader = Shader.Find("Hidden/ZeroEngine/ThresholdFocus");
            Assert.IsNotNull(shader);
            Assert.False(ShaderUtil.ShaderHasError(shader));
            Assert.AreEqual(2, shader.passCount);
        }
    }
}
