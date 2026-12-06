using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Tutorial.Tests.Runtime
{
    public sealed class TutorialObjectiveViewTests
    {
        [TestCase(TutorialObjectivePreset.Compact, false)]
        [TestCase(TutorialObjectivePreset.Bar, true)]
        [TestCase(TutorialObjectivePreset.Segmented, true)]
        public void PresetsRenderSuppliedCountsWithoutInterceptingInput(TutorialObjectivePreset preset, bool hasMeter)
        {
            var root = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            try
            {
                var view = TutorialObjectiveView.Create(root.GetComponent<RectTransform>(), preset);
                view.SetObjective("Practice dodging", "Complete three dodges.");
                var count = view.transform.Find("Count").GetComponent<TMP_Text>();
                var meter = view.transform.Find("MeterTrack");

                for (int i = 0; i <= 3; i++)
                {
                    view.SetProgress(i, 3, i == 3);
                    Assert.That(count.text, Is.EqualTo($"{i} / 3"));
                    Assert.That(meter.gameObject.activeSelf, Is.EqualTo(hasMeter));
                }

                Assert.That(view.GetComponentsInChildren<Graphic>(true).All(graphic => !graphic.raycastTarget), Is.True);
                view.SetProgress(0, 0);
                Assert.That(count.gameObject.activeSelf, Is.False);
                Assert.That(meter.gameObject.activeSelf, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FrameObservationRetainsCompletionAfterTheHudHides()
        {
            var root = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            var view = TutorialObjectiveView.Create(root.GetComponent<RectTransform>(), TutorialObjectivePreset.Segmented);
            var counter = view.transform.Find("Count").GetComponent<TMP_Text>();
            var probe = new TutorialObjectiveFrameProbe(view.gameObject, counter, "3 / 3");
            double elapsed = 0;

            void Observe() => probe.Observe(elapsed);

            Canvas.willRenderCanvases += Observe;
            try
            {
                for (int current = 0; current <= 3; current++)
                {
                    elapsed = current;
                    view.SetProgress(current, 3, current == 3);
                    Canvas.ForceUpdateCanvases();
                }

                elapsed = 3.7;
                view.gameObject.SetActive(false);
                Canvas.ForceUpdateCanvases();

                Assert.That(probe.VisibleCounts, Is.EqualTo(new[] { "0 / 3", "1 / 3", "2 / 3", "3 / 3" }));
                Assert.That(probe.VisibleTimes, Is.EqualTo(new[] { 0d, 1d, 2d, 3d }));
                Assert.That(probe.HiddenAt, Is.EqualTo(3.7));
            }
            finally
            {
                Canvas.willRenderCanvases -= Observe;
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SegmentedPresetUsesAnActualFractionForLargeTargetsAndResetsForTheNextObjective()
        {
            var root = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            try
            {
                var view = TutorialObjectiveView.Create(root.GetComponent<RectTransform>(), TutorialObjectivePreset.Segmented);
                view.SetObjective("Collect samples", "Recover twenty samples.");
                view.SetMaximumWidth(230);
                view.SetProgress(5, 20);
                var meter = view.transform.Find("MeterTrack");
                Assert.That(meter.Find("Segment1").gameObject.activeSelf, Is.False);
                Assert.That(((RectTransform)meter.Find("MeterFill")).anchorMax.x, Is.EqualTo(.25f));
                Assert.That(((RectTransform)view.transform).rect.width, Is.EqualTo(230));

                view.SetProgress(1, 3);
                Assert.That(meter.Find("MeterFill").gameObject.activeSelf, Is.False);
                Assert.That(meter.Find("Segment3").gameObject.activeSelf, Is.True);
                Assert.That(meter.Find("Segment4").gameObject.activeSelf, Is.False);
                Assert.That(meter.Find("Segment1").GetComponent<Image>().color,
                    Is.Not.EqualTo(meter.Find("Segment2").GetComponent<Image>().color));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
