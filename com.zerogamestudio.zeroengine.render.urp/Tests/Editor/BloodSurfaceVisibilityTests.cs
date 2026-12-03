using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Render.Tests
{
    public sealed class BloodSurfaceVisibilityTests
    {
        [Test]
        public void SourceAlphaAndNoiseCutoutAlsoRemoveTheStain()
        {
            const int size = 16;
            var shader = Shader.Find("Hidden/ZeroEngine/Blood/Surface");
            Assert.That(shader && shader.isSupported, Is.True);
            var material = new Material(shader);
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var previous = RenderTexture.active;
            try
            {
                material.SetTexture("_BloodMask", Texture2D.whiteTexture);
                material.SetVector("_StainFlip", Vector4.one);
                material.SetVector("_BloodSourceTexel", new Vector4(.25f, .25f, 4, 4));
                material.SetColor("_BloodColor", Color.red);
                material.SetFloat("_StainLoad", 1f);
                material.SetFloat("_StainDissolveScale", 30f);
                int Opacity(float tintAlpha, float sourceFade)
                {
                    material.SetColor("_Color", new Color(1, 1, 1, tintAlpha));
                    material.SetFloat("_StainSourceFade", sourceFade);
                    RenderTexture.active = target;
                    GL.Clear(false, true, Color.clear);
                    Graphics.Blit(Texture2D.whiteTexture, target, material);
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    int sum = 0;
                    foreach (var pixel in pixels.GetPixels32()) sum += pixel.a;
                    return sum;
                }
                int full = Opacity(1f, 1f);
                Assert.That(full, Is.GreaterThan(size * size));
                Assert.That(Opacity(.5f, 1f), Is.InRange(1, full * 3 / 4));
                Assert.That(Opacity(1f, .43f), Is.InRange(1, full - 1));
                Assert.That(Opacity(1f, 0f), Is.Zero);
                Assert.That(Opacity(1f, 1f), Is.EqualTo(full));
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(material);
            }
        }
    }
}
