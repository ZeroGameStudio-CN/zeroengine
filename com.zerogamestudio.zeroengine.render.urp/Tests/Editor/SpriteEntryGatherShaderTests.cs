using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Render.Entry;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class SpriteEntryGatherShaderTests
    {
        [Test]
        public void LoadSpriteEntryGather_CompilesCleanlyAndExposesPureGpuContract()
        {
            Shader shader = VfxShaderResourcesLoader.LoadSpriteEntryGather();
            Assert.That(shader, Is.Not.Null, "Expected ZeroEngine/VFX/SpriteEntryGather to load from Resources.");
            Assert.That(shader.name, Is.EqualTo("ZeroEngine/VFX/SpriteEntryGather"));
            Assert.That(shader.isSupported, Is.True, "SpriteEntryGather shader must be supported.");
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, "SpriteEntryGather shader must compile without errors.");

            var mat = new Material(shader);
            try
            {
                Assert.That(EntryPresentationShaderIds.SupportsGpuEntryStyle(mat), Is.True);
                Assert.That(EntryPresentationShaderIds.ReadDuration(mat), Is.EqualTo(0.56f).Within(0.001f));
                Assert.That(EntryPresentationShaderIds.UsesGridCondense(mat), Is.True);
                Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(mat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBloodSurge));

                Assert.That(mat.HasProperty("_ShadowColor"), Is.True);
                Assert.That(mat.HasProperty("_PrimaryColor"), Is.True);
                Assert.That(mat.HasProperty("_EdgeColor"), Is.True);
                Assert.That(mat.HasProperty("_AccentColor"), Is.True);
                Assert.That(mat.HasProperty("_FlashColor"), Is.True);
                Assert.That(mat.HasProperty("_PaletteApply"), Is.True);
                Assert.That(mat.HasProperty("_VisualPaletteMode"), Is.True);
                Assert.That(mat.HasProperty("_VisualPaletteInk"), Is.True);
                Assert.That(mat.HasProperty("_EntryGridState"), Is.True);
                Assert.That(mat.HasProperty("_EntryGridBounds"), Is.True);
                Assert.That(mat.HasProperty("_EntryGridTiming"), Is.True);
                Assert.That(mat.HasProperty("_GridBoss"), Is.True);
                Assert.That(mat.HasProperty("_GridCondense"), Is.True);
                Assert.That(mat.HasProperty("_GridFx"), Is.True);
                Assert.That(mat.HasProperty("_GatherSpriteRect"), Is.True);
                Assert.That(mat.HasProperty("_GatherBodyRect"), Is.True);
                Assert.That(mat.HasProperty("_GatherUvBasis"), Is.True);

                mat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseOff);
                Assert.That(EntryPresentationShaderIds.UsesGridCondense(mat), Is.False);
                Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(mat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseOff));

                mat.SetFloat(EntryPresentationShaderIds.GridCondense, EntryPresentationShaderIds.GridCondenseBalanced);
                Assert.That(EntryPresentationShaderIds.ReadGridCondenseTier(mat), Is.EqualTo(EntryPresentationShaderIds.GridCondenseBalanced));
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }
    }
}
