using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests
{
    public sealed class DescriptionDisclosureLifecycleTests
    {
        [Test]
        public void PassiveDescriptionsSharePageModeAndPlainContentHasNoToggle()
        {
            var root = new GameObject("Description host");
            try
            {
                var view = root.AddComponent<DescriptionDisclosureView>();
                var page = new DescriptionDisclosure();
                var fuller = new DescriptionContent("Name", "Base", "Rule");
                var plain = new DescriptionContent("Other", "Short");
                view.Bind(page, fuller.HasDetails);
                Assert.That(fuller.Body(view.DetailsVisible), Is.EqualTo("Base"));
                Assert.That(view.TryToggle(), Is.True);
                Assert.That(fuller.Body(view.DetailsVisible), Is.EqualTo("Base\n\nRule"));
                view.Bind(page, plain.HasDetails);
                Assert.That(view.TryToggle(), Is.False);
                Assert.That(plain.Body(true), Is.EqualTo("Short"));
                view.Bind(page, fuller.HasDetails);
                Assert.That(view.DetailsVisible, Is.True);
                Assert.That(new DescriptionContent(null, null, "Only rule").Body(true), Is.EqualTo("Only rule"));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [UnityTest]
        public IEnumerator InactiveViewRejoinsLatestModeWithOneListener()
        {
            var root = new GameObject("Description page");
            try
            {
                var view = root.AddComponent<DescriptionDisclosureView>();
                var button = new GameObject("Details button", typeof(RectTransform), typeof(Button)).GetComponent<Button>();
                button.transform.SetParent(root.transform);
                var details = new GameObject("Details");
                details.transform.SetParent(root.transform);
                var page = new DescriptionDisclosure();
                view.SetControls(button, details);
                view.Bind(page, true);
                view.enabled = false;
                page.SetExpanded(true);
                button.onClick.Invoke();
                Assert.That(view.TryToggle() || details.activeSelf, Is.False);
                view.enabled = true;
                yield return null;
                Assert.That(details.activeSelf, Is.True);
                int renders = 0;
                view.RenderRequested += expanded => renders++;
                button.onClick.Invoke();
                Assert.That(details.activeSelf, Is.False);
                Assert.That(renders, Is.EqualTo(1));
            }
            finally
            {
                Object.Destroy(root);
            }
        }
    }
}
