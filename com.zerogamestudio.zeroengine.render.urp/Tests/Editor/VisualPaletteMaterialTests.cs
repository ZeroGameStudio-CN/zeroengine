using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class VisualPaletteMaterialTests
    {
        [TestCase("Sprites/Default")]
        [TestCase("Universal Render Pipeline/2D/Sprite-Lit-Default")]
        [TestCase("Universal Render Pipeline/2D/Sprite-Unlit-Default")]
        [TestCase("Universal Render Pipeline/Particles/Unlit")]
        [TestCase("Universal Render Pipeline/Particles/Lit")]
        [TestCase("Universal Render Pipeline/Lit")]
        public void StandardAdapterImportsWithoutErrors(string authoredName)
        {
            string name = UrpVisualPalette.AdapterName(authoredName);
            Assert.That(name, Is.Not.Null);
            var shader = Shader.Find(name);
            Assert.That(shader && shader.isSupported, Is.True, name);
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, name);

            var mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                int passCount = Mathf.Max(1, mat.passCount);
                for (int pass = 0; pass < passCount; pass++)
                    ShaderUtil.CompilePass(mat, pass, true);
                Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, $"{name} compiled with shader errors.");

                if (GraphicsSettings.currentRenderPipeline != null && GraphicsSettings.useScriptableRenderPipelineBatching)
                {
                    var compat = typeof(ShaderUtil).GetMethod(
                        "GetSRPBatcherCompatibilityCode", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    var reason = typeof(ShaderUtil).GetMethod(
                        "GetSRPBatcherCompatibilityIssueReason", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    Assert.That(compat, Is.Not.Null, "ShaderUtil.GetSRPBatcherCompatibilityCode must exist.");
                    var shaderData = ShaderUtil.GetShaderData(shader);
                    int subshaderIndex = shaderData != null && shaderData.ActiveSubshaderIndex >= 0 ? shaderData.ActiveSubshaderIndex : 0;
                    int code = (int)compat.Invoke(null, new object[] { shader, subshaderIndex });
                    string issue = code == 0 ? "compatible" : reason?.Invoke(null, new object[] { shader, subshaderIndex, code }) as string;
                    Assert.That(code, Is.Zero, $"{name} (subshader {subshaderIndex}) must be SRP Batcher compatible (code={code}): {issue}");
                }
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void AdditiveParticleInkPreservesTextureHolesAndRestoresItsTrail()
        {
            var root = new GameObject("Palette particle with authored trail");
            root.AddComponent<ParticleSystem>();
            var renderer = root.GetComponent<ParticleSystemRenderer>();
            var original = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit"));
            original.SetFloat("_SrcBlend", (float)BlendMode.One);
            original.SetFloat("_DstBlend", (float)BlendMode.One);
            original.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            var texture = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            texture.SetPixels(new[] { Color.clear, Color.red });
            texture.Apply();
            original.SetTexture("_BaseMap", texture);
            renderer.sharedMaterial = original;
            renderer.trailMaterial = original;

            using var cache = new VisualPaletteMaterials(material => UrpVisualPalette.AdapterName(material.shader.name));
            cache.SetInk(new Color(.20f, .22f, .25f));
            try
            {
                var binding = cache.Bind(renderer, false);
                binding.Apply(true);
                var ink = renderer.sharedMaterial;
                Assert.That(ink, Is.Not.SameAs(original));
                Assert.That(renderer.trailMaterial, Is.SameAs(ink));
                Assert.That(ink.GetFloat("_VisualPaletteSourceBlend"), Is.EqualTo(1));
                Assert.That(ink.GetFloat("_DstBlend"), Is.EqualTo((float)BlendMode.OneMinusSrcAlpha));
                AssertInkPixels(ink);

                binding.Apply(false);
                Assert.That(renderer.sharedMaterial, Is.SameAs(original));
                binding.Apply(true);
                Assert.That(renderer.sharedMaterial, Is.SameAs(ink));
                cache.Clear();
                Assert.That(binding.IsCurrent, Is.False);
                Assert.That(renderer.sharedMaterial, Is.SameAs(original));
                Assert.That(renderer.trailMaterial, Is.SameAs(original));
                Assert.That(original.GetFloat("_DstBlend"), Is.EqualTo((float)BlendMode.One));
            }
            finally
            {
                cache.Clear();
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void SpriteAdapter_RendersVisibleInkWithoutSpritePerDrawAndPreservesTransparentHoles()
        {
            var shader = Shader.Find("Hidden/ZeroEngine/Palette/Sprite");
            Assert.That(shader && shader.isSupported, Is.True);
            var texture = new Texture2D(2, 1, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point };
            texture.SetPixels(new[] { Color.clear, Color.red });
            texture.Apply();
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            material.SetTexture("_MainTex", texture);
            material.SetColor("_Color", Color.white);
            material.SetFloat("_VisualPaletteMode", 1f);
            material.SetVector("_VisualPaletteInk", new Vector4(.20f, .22f, .25f, 1f));
            try
            {
                // GL.QUADS draws without SpriteRenderer per-draw properties, exercising the hasSpritePerDraw fallback.
                AssertInkPixels(material);
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(texture);
            }
        }

        private static void AssertInkPixels(Material material)
        {
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(32, 16, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var readback = new Texture2D(32, 16, TextureFormat.RGBA32, false, true);
            try
            {
                RenderTexture.active = target;
                GL.Clear(true, true, new Color(.75f, .75f, .75f, 1));
                GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    Assert.That(material.SetPass(0), Is.True);
                    GL.Begin(GL.QUADS);
                    GL.Color(Color.white);
                    GL.TexCoord2(0, 0); GL.Vertex3(0, 0, 0);
                    GL.TexCoord2(0, 1); GL.Vertex3(0, 1, 0);
                    GL.TexCoord2(1, 1); GL.Vertex3(1, 1, 0);
                    GL.TexCoord2(1, 0); GL.Vertex3(1, 0, 0);
                    GL.End();
                }
                finally { GL.PopMatrix(); }

                readback.ReadPixels(new Rect(0, 0, 32, 16), 0, 0);
                var hole = readback.GetPixel(4, 8);
                var ink = readback.GetPixel(27, 8);
                Assert.That(hole.r, Is.InRange(.70f, .80f));
                Assert.That(ink.r, Is.InRange(.12f, .40f));
                Assert.That(ink.b, Is.GreaterThan(ink.r));
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(readback);
            }
        }
    }
}
