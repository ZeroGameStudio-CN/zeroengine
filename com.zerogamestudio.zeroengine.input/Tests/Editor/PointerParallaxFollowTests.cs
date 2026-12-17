using System.Reflection;
using NUnit.Framework;
using UnityEngine;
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
    }
}
