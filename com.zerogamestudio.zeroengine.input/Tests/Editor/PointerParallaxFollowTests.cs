using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using ZeroEngine.Input;

namespace ZeroEngine.Input.Tests.Editor
{
    public sealed class PointerParallaxFollowTests
    {
        [Test]
        public void Update_WithNoMouseDevice_DoesNotThrowOrMoveTransform()
        {
            var go = new GameObject("Parallax", typeof(PointerParallaxFollow));
            try
            {
                var follow = go.GetComponent<PointerParallaxFollow>();
                go.transform.localPosition = new Vector3(1f, 2f, 3f);
                go.transform.localRotation = Quaternion.Euler(5f, 10f, 0f);
                typeof(PointerParallaxFollow).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(follow, null);

                Assert.DoesNotThrow(() =>
                    typeof(PointerParallaxFollow).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(follow, null));
                Assert.That(go.transform.localPosition, Is.EqualTo(new Vector3(1f, 2f, 3f)));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void Update_WhenPositionParallaxDisabled_DoesNotOverwriteAnimatedPosition()
        {
            var go = new GameObject("ParallaxNoPos", typeof(PointerParallaxFollow));
            try
            {
                var follow = go.GetComponent<PointerParallaxFollow>();
                go.transform.localPosition = new Vector3(1f, 2f, 3f);
                typeof(PointerParallaxFollow).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(follow, null);
                go.transform.localPosition = new Vector3(10f, 20f, 3f);

                typeof(PointerParallaxFollow).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(follow, null);

                Assert.That(go.transform.localPosition, Is.EqualTo(new Vector3(10f, 20f, 3f)));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void InputBindingService_ResetSwappedBinding_ClearsDuplicateSiblingAtomically()
        {
            var asset = ScriptableObject.CreateInstance<UnityEngine.InputSystem.InputActionAsset>();
            var map = asset.AddActionMap("Gameplay");
            var move = map.AddAction("Move", UnityEngine.InputSystem.InputActionType.Value);
            move.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/w", groups: "Keyboard")
                .With("Down", "<Keyboard>/s", groups: "Keyboard");
            var upId = move.bindings[1].id;
            var downId = move.bindings[2].id;
            using var service = new ZeroEngine.InputSystem.InputBindingService(asset);
            try
            {
                Assert.That(service.TryApplyOverride(move.id, upId, "<Keyboard>/s").Success, Is.True);
                Assert.That(move.bindings[1].effectivePath, Is.EqualTo("<Keyboard>/s"));
                Assert.That(move.bindings[2].effectivePath, Is.EqualTo("<Keyboard>/w"));

                // Resetting only Up must atomically reset Down too so W is not duplicated on both directions.
                Assert.That(service.ResetBinding(move.id, upId), Is.True);
                Assert.That(move.bindings[1].effectivePath, Is.EqualTo("<Keyboard>/w"));
                Assert.That(move.bindings[2].effectivePath, Is.EqualTo("<Keyboard>/s"));
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void PresentationTracker_OutOfOrderTouchTimestamp_DoesNotOverrideNewerHardwareIntent()
        {
            var pad = UnityEngine.InputSystem.InputSystem.AddDevice<UnityEngine.InputSystem.Gamepad>();
            try
            {
                var tracker = new ZeroEngine.InputSystem.InputDevicePresentationTracker();
                Assert.That(tracker.TryRecordIntent(pad.buttonSouth, 1f, eventTime: 12.0), Is.True);
                Assert.That(tracker.Current.Family, Is.EqualTo(ZeroEngine.InputSystem.InputDeviceFamily.Gamepad));

                // Stale touch at t=11 must not overwrite gamepad intent at t=12.
                Assert.That(tracker.RecordTouchIntent(null, eventTime: 11.0), Is.False);
                Assert.That(tracker.Current.Family, Is.EqualTo(ZeroEngine.InputSystem.InputDeviceFamily.Gamepad));

                // Newer touch at t=13 wins cleanly.
                Assert.That(tracker.RecordTouchIntent(null, eventTime: 13.0), Is.True);
                Assert.That(tracker.Current.Family, Is.EqualTo(ZeroEngine.InputSystem.InputDeviceFamily.Touch));
            }
            finally
            {
                UnityEngine.InputSystem.InputSystem.RemoveDevice(pad);
            }
        }
    }
}
