using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class ConversationPresenterTests
    {
        [Test]
        public void FocusSurvivesRedrawButNotANewSpeakerOrClose()
        {
            var model = new ConversationPresenter();
            Assert.True(model.Bind(1, "choose", 2));
            Assert.False(model.CanPick);
            model.Advance(.3f);
            Assert.AreEqual(0, model.Confirm());
            Assert.True(model.Move(-1));
            Assert.False(model.Bind(1, "choose", 2));
            Assert.AreEqual(1, model.Confirm());
            Assert.False(model.Select(2));
            Assert.True(model.Bind(2, "choose", 2));
            Assert.AreEqual(0, model.Confirm());
            Assert.True(model.Select(1));
            model.Close();
            Assert.AreEqual(-1, model.Confirm());
            model.Advance(.04f);
            Assert.That(model.Alpha, Is.InRange(.01f, .99f));
            model.Advance(.3f);
            Assert.Zero(model.Alpha);
        }

        [Test]
        public void PortraitNumberingIsTopToBottomAndNeverCrossesACell()
        {
            var first = ConversationPresenter.Portrait(0, 3, 2);
            var last = ConversationPresenter.Portrait(5, 3, 2);
            Assert.Less(first.xMax, 1f/3);
            Assert.Greater(first.yMin, .5f);
            Assert.Greater(last.xMin, 2f/3);
            Assert.Less(last.yMax, .5f);
            Assert.Throws<ArgumentOutOfRangeException>(() => ConversationPresenter.Portrait(6, 3, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => ConversationPresenter.Portrait(0, 3, 2, .5f));
        }

        [Test]
        public void ViewClearsButtonsAndFaceWhenDialogueEnds()
        {
            var root = new GameObject("test", typeof(RectTransform), typeof(CanvasGroup));
            GameObject Child()
            {
                var child = new GameObject("child", typeof(RectTransform));
                child.transform.SetParent(root.transform, false);
                return child;
            }
            try
            {
                var img = Child().AddComponent<RawImage>();
                var title = Child().AddComponent<Text>();
                var text = Child().AddComponent<Text>();
                var choice = Child().AddComponent<Text>();
                var panel = new ConversationPanel(root.GetComponent<CanvasGroup>(), img, title, text,
                    new[] { choice.rectTransform }, new[] { choice }, null);
                panel.Present(1, "line", "A", "B", Texture2D.whiteTexture, new Rect(0,0,1,1), new[] { "Yes" });
                panel.Advance(.36f);
                Assert.AreEqual("Yes", choice.text);
                Assert.True(img.enabled);
                Assert.True(choice.gameObject.activeInHierarchy);
                panel.Present(1, "end", "A", "C", null, default, null);
                Assert.False(img.enabled);
                Assert.False(choice.gameObject.activeSelf);
                Assert.AreEqual("C", text.text);
                panel.Close();
                panel.Advance(.4f);
                Assert.False(root.activeSelf);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void NonUniformStopsRemainEvenlySpaced()
        {
            var route = new[] { 1f, 10f, 14f };
            Assert.AreEqual(0, MapRouteRibbon.Project(-2, route));
            Assert.AreEqual(.5f, MapRouteRibbon.Project(10, route));
            Assert.AreEqual(.75f, MapRouteRibbon.Project(12, route));
            Assert.AreEqual(1, MapRouteRibbon.Project(200, route));
            Assert.Throws<ArgumentException>(() => MapRouteRibbon.Project(2, new[] { 1f, 1f }));
        }
    }
}
