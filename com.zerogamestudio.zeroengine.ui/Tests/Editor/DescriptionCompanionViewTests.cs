using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class DescriptionCompanionViewTests
    {
        private GameObject _canvasGo;
        private TextMeshProUGUI _styleText;
        private RectTransform _hostCard;

        [SetUp]
        public void SetUp()
        {
            _canvasGo = new GameObject("CompanionTestCanvas", typeof(RectTransform), typeof(Canvas));
            var hostGo = new GameObject("HostCard", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            hostGo.transform.SetParent(_canvasGo.transform, false);
            _hostCard = (RectTransform)hostGo.transform;

            var childGo = new GameObject("StyleText", typeof(RectTransform), typeof(TextMeshProUGUI));
            childGo.transform.SetParent(_hostCard, false);
            _styleText = childGo.GetComponent<TextMeshProUGUI>();
            _styleText.fontSize = 20f;
            _styleText.color = Color.white;
        }

        [TearDown]
        public void TearDown()
        {
            if (_canvasGo) Object.DestroyImmediate(_canvasGo);
            InlineChrome.ReleaseUnusedResources();
        }

        [Test]
        public void Create_ClonesHostSurfaceAndStripsChildrenAndLayoutGroups()
        {
            var companion = DescriptionCompanionView.Create(_hostCard, _styleText);
            Assert.That(companion, Is.Not.Null);
            Assert.That(companion.GetComponent<VerticalLayoutGroup>(), Is.Null);
            Assert.That(companion.Body, Is.Not.Null);
            Assert.That(companion.Scroll, Is.Not.Null);
            Assert.That(companion.AccentBar, Is.Not.Null);
            Assert.That(companion.Surface.gameObject.activeSelf, Is.False);
            Object.DestroyImmediate(companion.gameObject);
        }

        [Test]
        public void SetDockSide_MirrorsAccentBarAndViewportPadding()
        {
            var companion = DescriptionCompanionView.Create(null, _styleText, (RectTransform)_canvasGo.transform);
            companion.SetDockSide(true);
            Assert.That(companion.DockedOnRight, Is.True);
            Assert.That(companion.AccentBar.anchorMin.x, Is.EqualTo(0f));
            Assert.That(companion.Viewport.offsetMin.x, Is.GreaterThan(Mathf.Abs(companion.Viewport.offsetMax.x)));

            companion.SetDockSide(false);
            Assert.That(companion.DockedOnRight, Is.False);
            Assert.That(companion.AccentBar.anchorMin.x, Is.EqualTo(1f));
            Assert.That(Mathf.Abs(companion.Viewport.offsetMax.x), Is.GreaterThan(companion.Viewport.offsetMin.x));
            Object.DestroyImmediate(companion.gameObject);
        }

        [Test]
        public void Bind_AppliesAppearanceClampsHeightAndReleasesChromeOnDestroy()
        {
            var companion = DescriptionCompanionView.Create(null, _styleText, (RectTransform)_canvasGo.transform);
            var appearance = new CardAppearance(
                theme: InlineTheme.Default,
                accentColor: new Color32(218, 56, 66, 230),
                showOverflowChrome: true);
            companion.SetAppearance(appearance);

            string markup = InlineMarkup.Pill("ze-risk", "<b>Risk</b>") + "\n" +
                InlineMarkup.Divider(InlineDividerKind.Section) + "\n" +
                string.Join("\n", new string[24]);
            companion.Bind(markup, new Vector2(1280f, 180f), resetScroll: true);

            Assert.That(companion.Surface.gameObject.activeSelf, Is.True);
            Assert.That(companion.Surface.sizeDelta.y, Is.LessThanOrEqualTo(180.5f));
            Assert.That(companion.AccentBar.gameObject.activeSelf, Is.True);
            Assert.That(InlineChrome.GetBinding(companion.Body), Is.Not.Null);

            companion.Hide();
            Assert.That(companion.Surface.gameObject.activeSelf, Is.False);

            Object.DestroyImmediate(companion.gameObject);
            InlineChrome.ReleaseUnusedResources();
            Assert.That(InlineChrome.ActiveBindingCountForTests, Is.Zero);
        }

        [Test]
        public void DescriptionContent_CustomDetailsSeparatorIsHonored()
        {
            var content = new DescriptionContent("Title", "Summary", "Details", "\n---\n");
            Assert.That(content.Body(expanded: false), Is.EqualTo("Summary"));
            Assert.That(content.Body(expanded: true), Is.EqualTo("Summary\n---\nDetails"));
        }
    }
}
