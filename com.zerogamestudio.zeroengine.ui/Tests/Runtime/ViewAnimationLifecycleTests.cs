using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ZeroEngine.UI.Tests
{
    public sealed class ViewAnimationLifecycleTests
    {
        private sealed class Probe : UIViewBase
        {
            public int Custom;
            protected override Task PlayCustomOpenAnimation() { Custom++; return Task.CompletedTask; }
            protected override Task PlayCustomCloseAnimation(CancellationToken token) { Custom++; return Task.CompletedTask; }
        }

        private static IEnumerator WaitForTransition(Task task)
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            while (!task.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.IsTrue(task.IsCompleted, "A transition must finish even when the game is paused.");
            task.GetAwaiter().GetResult();
        }

        [UnityTest]
        public IEnumerator PausedClock_AllTransitionsReachBothEndpointsAndPreserveOverrides()
        {
            var root = new GameObject("View animation probe", typeof(RectTransform));
            var saved = Time.timeScale;
            try
            {
                Time.timeScale = 0;
                var view = root.AddComponent<Probe>();
                var config = new UIViewConfig();
                view.InternalInit(config);
                int closed = 0;
                foreach (UIAnimationType type in System.Enum.GetValues(typeof(UIAnimationType)))
                {
                    config.openAnimation = config.closeAnimation = type;
                    config.animationDuration = .005f;
                    var open = view.InternalOpenAsync(new UIOpenArgs { OnClosed = () => closed++ });
                    yield return WaitForTransition(open);
                    Assert.AreEqual(UIViewState.Opened, view.State);
                    Assert.AreEqual(1f, root.GetComponent<CanvasGroup>().alpha);
                    if (type == UIAnimationType.Scale) Assert.AreEqual(Vector3.one, root.transform.localScale);
                    if (type is UIAnimationType.SlideLeft or UIAnimationType.SlideRight or UIAnimationType.SlideTop or UIAnimationType.SlideBottom)
                        Assert.AreEqual(Vector2.zero, ((RectTransform)root.transform).anchoredPosition);
                    var close = view.InternalCloseAsync(null);
                    yield return WaitForTransition(close);
                    Assert.AreEqual(UIViewState.Closed, view.State);
                    Assert.IsFalse(root.activeSelf);
                    if (type == UIAnimationType.Scale) Assert.AreEqual(Vector3.zero, root.transform.localScale);
                }
                Assert.AreEqual(System.Enum.GetValues(typeof(UIAnimationType)).Length, closed);
                Assert.AreEqual(2, view.Custom);
            }
            finally
            {
                Time.timeScale = saved;
                Object.Destroy(root);
            }
        }
    }
}
