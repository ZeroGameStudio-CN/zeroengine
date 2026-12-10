using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BodyVisibleBoundsTests
    {
        [Test]
        public void AllBodyVisualUrpShaders_LoadAndCompileWithoutError()
        {
            var paths = new[]
            {
                BodyVisualResourcesLoader.BodyPath,
                BodyVisualResourcesLoader.SurfacePath,
                BodyVisualResourcesLoader.SpecksPath,
                BodyVisualResourcesLoader.StatusFinalPath,
                BodyVisualResourcesLoader.VisibleStatusPath,
                BodyVisualResourcesLoader.MaskReductionPath,
                BodyVisualResourcesLoader.BleedSurfacePath,
                BodyVisualResourcesLoader.BleedWorldDropsPath,
                BodyVisualResourcesLoader.IceFragmentsPath,
                BodyVisualResourcesLoader.PixelIceShardPath,
                BodyVisualResourcesLoader.PixelIcePuddlePath
            };
            foreach (var path in paths)
            {
                var shader = Resources.Load<Shader>(path);
                Assert.That(shader, Is.Not.Null, $"Expected shader resource at '{path}'.");
                Assert.That(shader.isSupported, Is.True, $"Shader '{path}' must be supported.");
                Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, $"Shader '{path}' must compile without errors.");
            }
        }

        [Test]
        public void BodyVisibleBounds_IsCoreRenderOwned_WithoutUrpOrEditorDependency()
        {
            var assembly = typeof(BodyVisibleBounds).Assembly;
            Assert.That(assembly.GetName().Name, Is.EqualTo("ZeroEngine.Render"));
            Assert.That(assembly.GetReferencedAssemblies().Select(a => a.Name),
                Does.Not.Contain("ZeroEngine.Render.Urp").And.Not.Contain("UnityEditor"));
        }

        [Test]
        public void MaskReduction_ComputesAccurateAsymmetricVisibleRect_OnGpu()
        {
            var reducerShader = BodyVisualResourcesLoader.LoadMaskReduction();
            Assert.That(reducerShader && reducerShader.isSupported && !ShaderUtil.ShaderHasError(reducerShader), Is.True);

            var maskSource = new Texture2D(256, 256, TextureFormat.RGBA32, false, true);
            var pixels = new Color[256 * 256];
            for (int y = 64; y < 208; y++)
                for (int x = 48; x < 144; x++)
                    pixels[y * 256 + x] = Color.white;
            maskSource.SetPixels(pixels);
            maskSource.Apply();

            var maskRt = new RenderTexture(256, 256, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
            var extentRt = new RenderTexture(1, 1, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
            var readback = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true);
            var reducerMat = new Material(reducerShader);
            var previous = RenderTexture.active;
            try
            {
                maskRt.Create();
                extentRt.Create();
                Graphics.Blit(maskSource, maskRt);

                Assert.That(BodyVisibleBounds.Render(maskRt, extentRt, reducerMat), Is.True);
                RenderTexture.active = extentRt;
                readback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
                readback.Apply();
                var encoded = readback.GetPixel(0, 0);

                // R/G = 1 - minUV, B/A = maxUV
                float minX = 1f - encoded.r;
                float minY = 1f - encoded.g;
                float maxX = encoded.b;
                float maxY = encoded.a;

                Assert.That(minX, Is.EqualTo((48f + 0.5f) / 256f).Within(0.01f));
                Assert.That(minY, Is.EqualTo((64f + 0.5f) / 256f).Within(0.01f));
                Assert.That(maxX, Is.EqualTo((143f + 0.5f) / 256f).Within(0.01f));
                Assert.That(maxY, Is.EqualTo((207f + 0.5f) / 256f).Within(0.01f));
            }
            finally
            {
                RenderTexture.active = previous;
                maskRt.Release();
                extentRt.Release();
                Object.DestroyImmediate(maskRt);
                Object.DestroyImmediate(extentRt);
                Object.DestroyImmediate(readback);
                Object.DestroyImmediate(maskSource);
                Object.DestroyImmediate(reducerMat);
            }
        }

        [Test]
        public void BodyVisibleBounds_AdvanceBindsExtentTexture_AndReleasesOnDispose()
        {
            var origin = new GameObject("SyntheticBoundsOwner");
            var texture = new Texture2D(16, 16);
            texture.SetPixels(Enumerable.Repeat(Color.white, 256).ToArray());
            texture.Apply();
            var sprite = Sprite.Create(texture, new Rect(0, 0, 16, 16), Vector2.one * 0.5f, 16f);
            var body = origin.AddComponent<SpriteRenderer>(); body.sprite = sprite;
            var source = origin.AddComponent<RenderPoseSource>(); source.Configure(body);
            var resources = BodyVisualResourcesLoader.Load();
            var visibleStatus = new Material(BodyVisualResourcesLoader.LoadVisibleStatus());
            var settings = BodyVisualSettings.For(BodyVisualKind.Weakened);
            settings.AppearanceTemplate = visibleStatus;
            BodyVisual visual = null;
            using var bounds = new BodyVisibleBounds(origin.transform, BodyVisualResourcesLoader.LoadMaskReduction());
            try
            {
                Assert.That(bounds.IsSupported, Is.True);
                visual = new BodyVisual(origin.transform, source, visibleStatus.shader, settings, resources);
                Assert.That(visual.Update(0.25f, body), Is.True);
                bounds.Advance();
                Assert.That(bounds.HasTextures, Is.True);
                var boundRenderers = origin.GetComponentsInChildren<Renderer>()
                    .Where(r => r != body && BodyVisibleBounds.UsesVisibleBounds(r.sharedMaterial)).ToArray();
                Assert.That(boundRenderers.Length, Is.GreaterThan(0));
                foreach (var r in boundRenderers)
                    Assert.That(r.sharedMaterial.GetTexture("_BodyVisibleBoundsTex"), Is.InstanceOf<RenderTexture>());

                bounds.Clear();
                Assert.That(bounds.HasTextures, Is.False);
            }
            finally
            {
                visual?.Dispose();
                Object.DestroyImmediate(origin);
                Object.DestroyImmediate(visibleStatus);
                Object.DestroyImmediate(sprite);
                Object.DestroyImmediate(texture);
            }
        }
    }
}
