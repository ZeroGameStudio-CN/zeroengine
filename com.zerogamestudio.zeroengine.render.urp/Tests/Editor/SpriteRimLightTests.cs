using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class SpriteRimLightTests
    {
        [Test]
        public void ConeSelection_UsesTheVisibleCenterAndRejectsBehindTheLight()
        {
            var host = new GameObject("Synthetic cone");
            try
            {
                var light = host.AddComponent<SpriteRimLight>();
                light.Shape = LightType.Spot; light.Radius = Vector2.one * 2;
                Assert.That(light.TryGetInfluence(Vector3.down, out var away, out float score), Is.True);
                Assert.That(score, Is.EqualTo(.5f).Within(.00001f));
                Assert.That(away, Is.EqualTo(Vector2.down));
                Assert.That(light.TryGetInfluence(Vector3.up, out _, out _), Is.False);
                light.enabled = false;
                Assert.That(light.TryGetInfluence(Vector3.down, out _, out _), Is.False);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [Test]
        public void SilhouetteOutlineRegistry_TracksClampsAndClearsEntries()
        {
            var host = new GameObject("Outline registry test");
            var renderer = host.AddComponent<MeshRenderer>();
            try
            {
                SpriteSilhouetteOutlineRegistry.ClearAll();
                Assert.That(SpriteSilhouetteOutlineRegistry.ActiveCount, Is.EqualTo(0));

                var hdrBlue = new Color(0.25f, 1.3f, 3.2f, 1f);
                SpriteSilhouetteOutlineRegistry.SetOutline(renderer, hdrBlue, pixelWidth: 9);
                Assert.That(SpriteSilhouetteOutlineRegistry.ActiveCount, Is.EqualTo(1));
                Assert.That(SpriteSilhouetteOutlineRegistry.TryGetOutline(renderer, out var color, out int width, out bool lit, out float colorScale), Is.True);
                Assert.That(color, Is.EqualTo(hdrBlue));
                Assert.That(width, Is.EqualTo(4), "Pixel width should clamp to [1, 4].");
                Assert.That(lit, Is.False, "Default outline mode stays unlit for backwards compatibility.");
                Assert.That(colorScale, Is.EqualTo(1f));

                SpriteSilhouetteOutlineRegistry.SetOutline(renderer, hdrBlue, pixelWidth: 2, lit: true, colorScale: 0.5f);
                Assert.That(SpriteSilhouetteOutlineRegistry.TryGetOutline(renderer, out color, out width, out lit, out colorScale), Is.True);
                Assert.That(width, Is.EqualTo(2));
                Assert.That(lit, Is.True);
                Assert.That(colorScale, Is.EqualTo(0.5f));

                SpriteSilhouetteOutlineRegistry.SetOutline(renderer, hdrBlue, pixelWidth: 2, lit: true, colorScale: 0f);
                Assert.That(SpriteSilhouetteOutlineRegistry.ActiveCount, Is.EqualTo(0), "Zero color scale should clear the outline entry.");

                SpriteSilhouetteOutlineRegistry.SetOutline(renderer, hdrBlue, pixelWidth: 1);
                SpriteSilhouetteOutlineRegistry.SetOutline(renderer, Color.clear, pixelWidth: 1);
                Assert.That(SpriteSilhouetteOutlineRegistry.ActiveCount, Is.EqualTo(0));
                Assert.That(SpriteSilhouetteOutlineRegistry.TryGetOutline(renderer, out _, out _), Is.False);
            }
            finally
            {
                SpriteSilhouetteOutlineRegistry.ClearAll();
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void RendererAssembly_DoesNotReferenceConsumerGameplay()
        {
            var assembly = typeof(SpriteRimLighting).Assembly;
            Assert.That(assembly.GetName().Name, Is.EqualTo("ZeroEngine.Render.Urp"));
            foreach (var reference in assembly.GetReferencedAssemblies())
                Assert.That(reference.Name.StartsWith("POB"), Is.False, reference.FullName);
        }
    }
}
