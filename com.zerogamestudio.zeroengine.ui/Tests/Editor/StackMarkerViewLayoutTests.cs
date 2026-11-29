using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.Combat;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class StackMarkerViewLayoutTests
    {
        private GameObject canvasObject;
        private Texture2D texture;
        private Sprite sprite;

        [SetUp]
        public void CreateInputs()
        {
            canvasObject = new GameObject("Stack Marker Layout Test", typeof(Canvas));
            texture = new Texture2D(2, 2);
            sprite = Sprite.Create(texture, new Rect(0, 0, 2, 2), new Vector2(.5f, .5f));
        }

        [TearDown]
        public void ReleaseInputs()
        {
            Object.DestroyImmediate(canvasObject);
            Object.DestroyImmediate(sprite);
            Object.DestroyImmediate(texture);
        }

        [Test]
        public void CurrentCountCentersAutomaticMarkersWithoutChangingTheDefaultLayout()
        {
            var canvas = canvasObject.GetComponent<Canvas>();
            var legacy = StackMarkerView.Create(canvas);
            var current = StackMarkerView.Create(canvas, StackMarkerView.PresentationOptions.LayoutByCount);
            var row = new StackMarkerView.Row("stacks", sprite, 4, 12);
            legacy.SetRows(new[] { new StackMarkerView.Row("stacks", sprite, 4, 12, StackMarkerView.LayoutMode.PerStack) });
            current.SetRows(new[] { row });

            Assert.That(Marks(legacy).Select(mark => mark.x).OrderBy(x => x), Is.EqualTo(new[] { -65f, -39f, -13f, 13f }));
            Assert.That(Marks(current).Select(mark => mark.x).OrderBy(x => x), Is.EqualTo(new[] { -39f, -13f, 13f, 39f }));

            current.SetRows(new[] { row.WithCount(1) });
            Assert.That(Marks(current).Select(mark => mark.x), Is.EqualTo(new[] { 0f }));
        }

        [Test]
        public void WrappedTailCentersItsOccupiedMarkers()
        {
            var canvas = canvasObject.GetComponent<Canvas>();
            var current = StackMarkerView.Create(canvas, StackMarkerView.PresentationOptions.LayoutByCount);
            var row = new StackMarkerView.Row("wrapped", sprite, 6, 12, StackMarkerView.LayoutMode.Wrapped);
            current.SetRows(new[] { row });

            var lines = Marks(current).GroupBy(mark => mark.y).OrderBy(line => line.Key).ToArray();
            Assert.That(lines, Has.Length.EqualTo(2));
            Assert.That(lines[0].Select(mark => mark.x).OrderBy(x => x), Is.EqualTo(new[] { -39f, -13f, 13f, 39f }));
            Assert.That(lines[1].Select(mark => mark.x).OrderBy(x => x), Is.EqualTo(new[] { -13f, 13f }));
        }

        private static Vector2[] Marks(StackMarkerView view) => view.GetComponentsInChildren<Image>(true)
            .Where(image => image.gameObject.activeSelf && image.enabled)
            .Select(image => image.rectTransform.anchoredPosition)
            .ToArray();
    }
}
