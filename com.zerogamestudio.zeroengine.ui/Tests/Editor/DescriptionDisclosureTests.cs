using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class DescriptionDisclosureTests
    {
        private GameObject _root;
        private DescriptionDisclosureView _view;
        private DescriptionDisclosure _page;
        private Button _button;
        private GameObject _details;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Description");
            _view = _root.AddComponent<DescriptionDisclosureView>();
            _button = NewButton();
            _details = new GameObject("Details");
            _details.transform.SetParent(_root.transform);
            _page = new DescriptionDisclosure();
            _view.SetControls(_button, _details);
            _view.Bind(_page, true);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        [Test]
        public void ShortItemHidesHintAndPreservesModeForNextItem()
        {
            Assert.That(_details.activeSelf, Is.False);
            _button.onClick.Invoke();
            Assert.That(_details.activeSelf, Is.True);
            _view.Bind(_page, false);
            Assert.That(_button.gameObject.activeSelf || _details.activeSelf, Is.False);
            Assert.That(_view.TryToggle(), Is.False);
            _view.Bind(_page, true);
            Assert.That(_button.gameObject.activeSelf && _details.activeSelf, Is.True);
        }

        [Test]
        public void RecycledViewDetachesPreviousPageAndButton()
        {
            var nextPage = new DescriptionDisclosure(true);
            _view.Bind(nextPage, true);
            var nextButton = NewButton();
            _view.SetControls(nextButton, _details);
            int renders = 0;
            _view.RenderRequested += expanded => renders++;
            _page.SetExpanded(true);
            _button.onClick.Invoke();
            Assert.That(renders, Is.Zero);
            nextButton.onClick.Invoke();
            Assert.That(nextPage.Expanded || _details.activeSelf, Is.False);
            Assert.That(renders, Is.EqualTo(1));
        }

        [Test]
        public void ShortAndDetailedCardsCanShareTheSamePage()
        {
            var other = new GameObject("Short description");
            other.transform.SetParent(_root.transform);
            var shortView = other.AddComponent<DescriptionDisclosureView>();
            shortView.Bind(_page, false);
            Assert.That(_view.TryToggle(), Is.True);
            Assert.That(_view.DetailsVisible, Is.True);
            Assert.That(shortView.DetailsVisible || shortView.TryToggle(), Is.False);
            shortView.Bind(_page, true);
            Assert.That(shortView.DetailsVisible, Is.True);
        }

        private Button NewButton()
        {
            var child = new GameObject("Details Button", typeof(RectTransform), typeof(Button));
            child.transform.SetParent(_root.transform);
            return child.GetComponent<Button>();
        }
    }
}
