using System;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.GameFeel.Unity.Tests
{
    public sealed class CameraShakeHostTests
    {
        private GameObject cameraGo;
        private Camera cam;
        private CameraShakeHost host;

        [SetUp]
        public void SetUp()
        {
            cameraGo = new GameObject("CameraShakeHostTestCamera");
            cameraGo.transform.SetPositionAndRotation(new Vector3(10f, 5f, -45f), Quaternion.identity);
            cam = cameraGo.AddComponent<Camera>();
            cam.orthographic = false;
            cam.fieldOfView = 25f;
            cam.cameraType = CameraType.Game;
            host = cameraGo.AddComponent<CameraShakeHost>();
            host.ReferenceDistanceProvider = _ => 45f;
        }

        [TearDown]
        public void TearDown()
        {
            if (cameraGo) UnityEngine.Object.DestroyImmediate(cameraGo);
        }

        [Test]
        public void BorrowAndRestore_LeavesZeroDrift_AndHandlesNestedRenderBorrows()
        {
            var spec = new CameraShakeSpec(0.01f, 20f, 0.1f, 0.1f);
            host.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 5u));

            Vector3 originalPos = cam.transform.position;
            Quaternion originalRot = cam.transform.rotation;

            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 1), Is.True);
            Assert.That(host.IsPoseBorrowed, Is.True);
            Assert.That(host.CleanPosition, Is.EqualTo(originalPos));
            Vector3 shakenPos = cam.transform.position;
            Assert.That(shakenPos.x, Is.GreaterThan(originalPos.x));

            // Nested borrow (e.g. reflection or sub-camera) must not double-apply or re-sample.
            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 1), Is.True);
            Assert.That(cam.transform.position, Is.EqualTo(shakenPos));

            host.EndRenderBorrow();
            Assert.That(host.IsPoseBorrowed, Is.True);
            Assert.That(cam.transform.position, Is.EqualTo(shakenPos));

            host.EndRenderBorrow();
            Assert.That(host.IsPoseBorrowed, Is.False);
            Assert.That(cam.transform.position, Is.EqualTo(originalPos));
            Assert.That(cam.transform.rotation, Is.EqualTo(originalRot));
        }

        [Test]
        public void WorldOffsetClampProvider_ConfinesShakeWithinRoomBoundarySlack()
        {
            host.WorldOffsetClampProvider = (_, _, desired) =>
                new Vector2(Mathf.Clamp(desired.x, -0.02f, 0.02f), Mathf.Clamp(desired.y, 0f, 0f));

            var spec = new CameraShakeSpec(0.015f, 20f, 0.1f, 0.1f);
            host.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, directionX: 0.7f, directionY: 0.7f, seed: 9u));

            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 1), Is.True);
            Assert.That(Mathf.Abs(cam.transform.position.x - 10f), Is.LessThanOrEqualTo(0.02001f));
            Assert.That(cam.transform.position.y, Is.EqualTo(5f).Within(1e-5f));
            host.EndRenderBorrow();
        }

        [Test]
        public void ExternalTeleportDuringRender_IsNotClobberedOnRestore()
        {
            var spec = new CameraShakeSpec(0.01f, 20f, 0.1f, 0.1f);
            host.Submit(new CameraShakeRequest(spec, CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 13u));

            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 1), Is.True);
            Vector3 teleported = new(99f, 88f, -45f);
            cam.transform.position = teleported;
            host.EndRenderBorrow();

            Assert.That(cam.transform.position, Is.EqualTo(teleported));
        }

        [Test]
        public void PerspectiveAndOrthographicViewportHeight_ScaleConsistently()
        {
            float perspectiveHeight = host.ResolveViewportWorldHeight();
            Assert.That(perspectiveHeight, Is.EqualTo(2f * 45f * Mathf.Tan(12.5f * Mathf.Deg2Rad)).Within(1e-3f));

            cam.orthographic = true;
            cam.orthographicSize = 7.5f;
            Assert.That(host.ResolveViewportWorldHeight(), Is.EqualTo(15f).Within(1e-4f));
        }

        [Test]
        public void BakeDecayCurve_CachesIdAndSamplesLinearly()
        {
            var curve = AnimationCurve.Linear(0f, 1f, 1f, 0f);
            int id1 = host.BakeDecayCurve(curve);
            int id2 = host.BakeDecayCurve(curve);
            Assert.That(id1, Is.GreaterThanOrEqualTo(0));
            Assert.That(id2, Is.EqualTo(id1));
            Assert.That(host.CurveTable.Evaluate(id1, 0.5f), Is.EqualTo(0.5f).Within(0.02f));
        }

        [Test]
        public void LegacyCameraImpactShake_DelegatesToHostWithoutClobberingOtherLayers()
        {
#pragma warning disable CS0618
            var legacy = cameraGo.AddComponent<CameraImpactShake>();
            var combatHandle = host.Submit(new CameraShakeRequest(
                new CameraShakeSpec(0.008f, 24f, 0.2f, 0.2f),
                CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 1u));

            Assert.That(legacy.Play(Vector2.up, 0.5f, 0.2f), Is.True);
            Assert.That(legacy.IsPlaying, Is.True);
            // Weaker legacy call rejected while stronger is playing.
            Assert.That(legacy.Play(Vector2.right, 0.1f, 0.2f), Is.False);

            // Stopping legacy cancels only its own lease, leaving combat intact.
            legacy.Stop();
            Assert.That(legacy.IsPlaying, Is.False);
            Assert.That(host.IsPlaying(combatHandle), Is.True);
#pragma warning restore CS0618
        }

        [Test]
        public void ReviewRegressions_ZeroSampleDoesNotLeakBorrow_IndependentPosRotRestore_AndPauseSyncOnSubmit()
        {
            // 1) Idle frame BeginRenderBorrow returns false and does NOT wedge borrowDepth.
            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 1), Is.False);
            Assert.That(host.IsPoseBorrowed, Is.False);

            // Subsequent shake on next frame still borrows cleanly without needing a bogus EndRenderBorrow.
            var rollSpec = new CameraShakeSpec(0.01f, 20f, 0.1f, 0.1f, CameraShakeAxes.XYRoll, rollDegreesPerUnit: 25f);
            host.Submit(new CameraShakeRequest(rollSpec, CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 5u));
            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 2), Is.True);
            Assert.That(Quaternion.Angle(cam.transform.rotation, Quaternion.identity), Is.GreaterThan(0.01f));

            // 2) External position teleport during roll shake still restores shaken rotation independently.
            Vector3 teleported = new(77f, 66f, -45f);
            cam.transform.position = teleported;
            host.EndRenderBorrow();
            Assert.That(cam.transform.position, Is.EqualTo(teleported));
            Assert.That(Quaternion.Angle(cam.transform.rotation, Quaternion.identity), Is.LessThan(1e-3f),
                "Unmodified shaken roll must still restore even when external code teleports position.");

            // 3) Pause transition syncs immediately on Submit (no 1-frame drop on unpause or leak on pause).
            bool paused = true;
            host.IsPausedProvider = () => paused;
            host.ResetShake();
            var hWhilePaused = host.Submit(new CameraShakeRequest(
                new CameraShakeSpec(0.01f, 20f, 0.1f, 0.1f), CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f));
            Assert.That(hWhilePaused.IsValid, Is.False, "Combat shake submitted on pause frame must be rejected immediately.");

            paused = false;
            var hOnUnpause = host.Submit(new CameraShakeRequest(
                new CameraShakeSpec(0.01f, 20f, 0.1f, 0.1f), CameraShakeLayer.Impact, CameraShakeRole.Normal, 1f, 0f));
            Assert.That(hOnUnpause.IsValid, Is.True, "Combat shake submitted on unpause frame must be accepted immediately.");

            // 4) Small external rotation (0.1 deg) during pure-XY shake must NOT be overwritten on restore.
            host.IsPausedProvider = null;
            host.ResetShake();
            cam.transform.SetPositionAndRotation(new Vector3(10f, 5f, -45f), Quaternion.identity);
            host.Submit(new CameraShakeRequest(
                new CameraShakeSpec(0.01f, 20f, 0.1f, 0.1f, CameraShakeAxes.XY), CameraShakeLayer.Impact, directionX: 1f, directionY: 0f, seed: 3u));
            Assert.That(host.BeginRenderBorrow(0.016f, explicitFrame: 10), Is.True);
            Quaternion smallExternalRot = Quaternion.Euler(0f, 0f, 0.1f);
            cam.transform.rotation = smallExternalRot;
            host.EndRenderBorrow();
            Assert.That(Quaternion.Angle(cam.transform.rotation, smallExternalRot), Is.LessThan(1e-4f),
                "Pure-XY shake never touched rotation and must preserve small external rotation.");
        }
    }
}
