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
        public void LoadSpriteEntryGather_CompilesCleanlyAndExposesMaterialDrivenContract()
        {
            Shader shader = VfxShaderResourcesLoader.LoadSpriteEntryGather();
            Assert.That(shader, Is.Not.Null, "Expected ZeroEngine/VFX/SpriteEntryGather to load from Resources.");
            Assert.That(shader.name, Is.EqualTo("ZeroEngine/VFX/SpriteEntryGather"));
            Assert.That(shader.isSupported, Is.True, "SpriteEntryGather shader must be supported.");
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, "SpriteEntryGather shader must compile without errors.");

            var mat = new Material(shader);
            try
            {
                Assert.That(EntryPresentationShaderIds.SupportsFragments(mat), Is.True);
                Assert.That(EntryPresentationShaderIds.ReadEntryMode(mat), Is.EqualTo(EntryPresentationShaderIds.ModeOverlaySlashRift));
                Assert.That(EntryPresentationShaderIds.UsesFastBodyReveal(mat), Is.True);
                Assert.That(EntryPresentationShaderIds.ReadBodyRevealAt(mat), Is.EqualTo(0.365f).Within(0.001f));
                Assert.That(EntryPresentationShaderIds.ReadDuration(mat), Is.EqualTo(0.56f).Within(0.001f));

                Assert.That(mat.HasProperty("_ShadowColor"), Is.True);
                Assert.That(mat.HasProperty("_PrimaryColor"), Is.True);
                Assert.That(mat.HasProperty("_AccentColor"), Is.True);
                Assert.That(mat.HasProperty("_FlashColor"), Is.True);
                Assert.That(mat.HasProperty("_PaletteApply"), Is.True);
                Assert.That(mat.HasProperty("_VisualPaletteMode"), Is.True);
                Assert.That(mat.HasProperty("_VisualPaletteInk"), Is.True);
                Assert.That(mat.HasProperty("_CrossSlashStrength"), Is.True);
                Assert.That(mat.HasProperty("_PeelPattern"), Is.True);
                Assert.That(mat.HasProperty("_GlitchBands"), Is.True);
                Assert.That(mat.HasProperty("_GlitchMaxPixels"), Is.True);
                Assert.That(mat.HasProperty("_FlowCraft"), Is.True);
                Assert.That(mat.HasProperty("_FlowTiming"), Is.True);
                Assert.That(mat.HasProperty("_EntryGridState"), Is.True);
                Assert.That(mat.HasProperty("_EntryGridBounds"), Is.True);
                Assert.That(mat.HasProperty("_EntryGridTiming"), Is.True);
                Assert.That(mat.HasProperty("_GridBoss"), Is.True);
                Assert.That(mat.HasProperty("_GridStyle"), Is.True);
                Assert.That(mat.HasProperty("_GridCondense"), Is.True);
                Assert.That(mat.HasProperty("_GridSettleFlash"), Is.True);
                Assert.That(mat.HasProperty("_GridSparkle"), Is.True);
                Assert.That(mat.HasProperty("_GridFx"), Is.True);
                Assert.That(EntryPresentationShaderIds.UsesGridCondense(mat), Is.False);
                Assert.That(EntryPresentationShaderIds.ReadGridSettleFlash(mat), Is.EqualTo(EntryPresentationShaderIds.GridSettleFlashOff));
                Assert.That(EntryPresentationShaderIds.ReadGridSparkle(mat), Is.EqualTo(EntryPresentationShaderIds.GridSparkleOff));
                Assert.That(EntryPresentationShaderIds.UsesFlowCraft(mat), Is.False);
                Assert.That(EntryPresentationShaderIds.ReadFlowTiming(mat), Is.EqualTo(EntryPresentationShaderIds.DefaultLegacyFlowTiming));

                mat.SetFloat(EntryPresentationShaderIds.EntryMode, EntryPresentationShaderIds.ModeLegacy);
                mat.SetFloat(EntryPresentationShaderIds.FlowCraft, 1f);
                mat.SetVector(EntryPresentationShaderIds.FlowTiming, EntryPresentationShaderIds.DefaultFlowCraftTiming);
                Assert.That(EntryPresentationShaderIds.UsesFlowCraft(mat), Is.True);
                Assert.That(EntryPresentationShaderIds.UsesFastBodyReveal(mat), Is.False);
                Assert.That(EntryPresentationShaderIds.ReadFlowTiming(mat), Is.EqualTo(EntryPresentationShaderIds.DefaultFlowCraftTiming));
            }
            finally
            {
                Object.DestroyImmediate(mat);
            }
        }
    }
}
