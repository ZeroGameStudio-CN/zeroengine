using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TextCore;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests
{
    public sealed class InlineChromeLifecycleTests
    {
        static readonly FieldInfo TmpSettingsInstanceField =
            typeof(TMP_Settings).GetField("s_Instance", BindingFlags.Static | BindingFlags.NonPublic);

        GameObject root;
        TMP_Settings temporaryTmpSettings;
        TMP_FontAsset testFont;
        Texture2D testFontAtlas;
        Material testFontMaterial;

        [SetUp]
        public void SetUp()
        {
            InlineChrome.ForceInsideCanvasRebuildForTests = false;
            if (TMP_Settings.LoadDefaultSettings() == null)
            {
                temporaryTmpSettings = ScriptableObject.CreateInstance<TMP_Settings>();
                temporaryTmpSettings.hideFlags = HideFlags.HideAndDontSave;
                TmpSettingsInstanceField?.SetValue(null, temporaryTmpSettings);
            }
            root = new GameObject("InlineChromeRuntimeCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            var canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            ((RectTransform)root.transform).sizeDelta = new Vector2(1280f, 720f);

            testFont = CreateTestFontAsset();
            if (temporaryTmpSettings && !TMP_Settings.defaultFontAsset)
                TMP_Settings.defaultFontAsset = testFont;
        }

        [TearDown]
        public void TearDown()
        {
            InlineChrome.ForceInsideCanvasRebuildForTests = false;
            if (root)
                Object.Destroy(root);
            if (testFont)
                Object.Destroy(testFont);
            if (testFontMaterial)
                Object.Destroy(testFontMaterial);
            if (testFontAtlas)
                Object.Destroy(testFontAtlas);
            testFont = null;
            testFontMaterial = null;
            testFontAtlas = null;
            if (temporaryTmpSettings)
            {
                if (ReferenceEquals(TmpSettingsInstanceField?.GetValue(null), temporaryTmpSettings))
                    TmpSettingsInstanceField?.SetValue(null, null);
                Object.Destroy(temporaryTmpSettings);
                temporaryTmpSettings = null;
            }
        }

        TMP_FontAsset CreateTestFontAsset()
        {
            testFontAtlas = new Texture2D(64, 64, TextureFormat.Alpha8, false)
            {
                name = "InlineChromeRuntimeFontAtlas",
                hideFlags = HideFlags.HideAndDontSave
            };
            var shader = Shader.Find("TextMeshPro/Mobile/Distance Field") ?? Shader.Find("UI/Default");
            testFontMaterial = new Material(shader)
            {
                name = "InlineChromeRuntimeFontMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            testFontMaterial.SetTexture(ShaderUtilities.ID_MainTex, testFontAtlas);

            var asset = ScriptableObject.CreateInstance<TMP_FontAsset>();
            asset.name = "InlineChromeRuntimeFont";
            asset.hideFlags = HideFlags.HideAndDontSave;
            const BindingFlags nonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(TMP_Asset).GetField("m_Version", nonPublicInstance)?.SetValue(asset, "1.1.0");
            typeof(TMP_FontAsset).GetField("m_AtlasWidth", nonPublicInstance)?.SetValue(asset, 64);
            typeof(TMP_FontAsset).GetField("m_AtlasHeight", nonPublicInstance)?.SetValue(asset, 64);
            typeof(TMP_FontAsset).GetField("m_AtlasPadding", nonPublicInstance)?.SetValue(asset, 1);
            asset.atlasPopulationMode = AtlasPopulationMode.Static;
            asset.atlasTextures = new[] { testFontAtlas };
            asset.material = testFontMaterial;
            asset.hashCode = TMP_TextUtilities.GetSimpleHashCode(asset.name);
            asset.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(testFontMaterial.name);
            var face = new FaceInfo
            {
                familyName = "InlineChromeRuntime",
                styleName = "Regular",
                pointSize = 32,
                scale = 1f,
                lineHeight = 36f,
                ascentLine = 28f,
                capLine = 24f,
                meanLine = 16f,
                baseline = 0f,
                descentLine = -8f,
                superscriptOffset = 22f,
                superscriptSize = 0.5f,
                subscriptOffset = -4f,
                subscriptSize = 0.5f,
                underlineOffset = -4f,
                underlineThickness = 2f,
                strikethroughOffset = 12f,
                strikethroughThickness = 2f,
                tabWidth = 32f
            };
            asset.faceInfo = face;

            var glyphs = new List<Glyph>(96);
            var chars = new List<TMP_Character>(96);
            for (uint ch = 32; ch <= 126; ch++)
            {
                uint index = ch - 31;
                bool isSpace = ch == 32;
                var metrics = isSpace
                    ? new GlyphMetrics(0f, 0f, 0f, 0f, 10f)
                    : new GlyphMetrics(14f, 22f, 1f, 22f, 16f);
                var rect = isSpace ? new GlyphRect(0, 0, 0, 0) : new GlyphRect(2, 2, 14, 22);
                var glyph = new Glyph(index, metrics, rect, 1f, 0);
                glyphs.Add(glyph);
                chars.Add(new TMP_Character(ch, asset, glyph));
            }
            typeof(TMP_FontAsset).GetField("m_GlyphTable", nonPublicInstance)?.SetValue(asset, glyphs);
            typeof(TMP_FontAsset).GetField("m_CharacterTable", nonPublicInstance)?.SetValue(asset, chars);
            asset.ReadFontAssetDefinition();
            return asset;
        }

        [UnityTest]
        public IEnumerator PlayModePump_FlushesDeferredCanvasRebuildUpdatesAndCleansUpOnDispose()
        {
            using var icons = InlineProceduralSpriteAssets.CreateBuiltInTelemetryIcons(
                stacksName: "rt_s", timerName: "rt_t", pulseName: "rt_p");
            var theme = new InlineTheme(spriteAsset: icons.Asset, spriteNamePrefix: "rt_");

            var go = new GameObject("RuntimeLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(root.transform, false);
            ((RectTransform)go.transform).sizeDelta = new Vector2(380f, 160f);
            var label = go.GetComponent<TextMeshProUGUI>();
            label.font = testFont;
            label.fontSize = 22f;
            label.richText = true;

            var binding = InlineChrome.Attach(label, theme);
            string rich = InlineMarkup.Pill("p", InlineMarkup.Icon("rt_t", 0.2f) + "5s")
                + "\n" + InlineMarkup.Divider(InlineDividerKind.Header)
                + "\nRuntime description";
            label.text = rich;
            label.ForceMeshUpdate(false, false);

            InlineChrome.ForceInsideCanvasRebuildForTests = true;
            binding.Prepare(rich);
            binding.Refresh(forceMeshUpdate: false);
            Assert.That(InlineChrome.HasPumpForTests, Is.True);
            Assert.That(binding.ActivePillCount, Is.Zero);

            // Release Canvas rebuild guard and wait one frame for InlineChromePump.LateUpdate.
            InlineChrome.ForceInsideCanvasRebuildForTests = false;
            yield return null;

            Assert.That(label.spriteAsset, Is.Not.Null);
            Assert.That(binding.ActivePillCount, Is.EqualTo(1));
            Assert.That(binding.ActiveDividerCount, Is.EqualTo(1));

            binding.Dispose();
            yield return null;

            Assert.That(InlineChrome.ActiveBindingCountForTests, Is.Zero);
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.False);
            Assert.That(InlineChrome.HasPumpForTests, Is.False);
            Assert.That(InlineChrome.HasSharedPillResourcesForTests, Is.False);
        }

        [UnityTest]
        public IEnumerator RepeatedCardOpenCloseCycles_KeepResourcesStableAndCleanOnDestroy()
        {
            using var icons = InlineProceduralSpriteAssets.CreateBuiltInTelemetryIcons(
                stacksName: "eq_s", timerName: "eq_t", pulseName: "eq_p");
            var theme = new InlineTheme(
                pillStyles: new Dictionary<string, InlinePillStyle>
                {
                    ["affix"] = new InlinePillStyle(new Color32(28, 34, 44, 224), new Color32(120, 200, 240, 160))
                },
                spriteAsset: icons.Asset,
                spriteNamePrefix: "eq_");

            var hostGo = new GameObject("EquipmentCardHost", typeof(RectTransform), typeof(TextMeshProUGUI));
            hostGo.transform.SetParent(root.transform, false);
            ((RectTransform)hostGo.transform).sizeDelta = new Vector2(420f, 260f);
            var host = hostGo.GetComponent<TextMeshProUGUI>();
            host.font = testFont;
            host.fontSize = 22f;

            var card = DescriptionCardView.Create(host);
            var page = new DescriptionDisclosure();
            var appearance = new CardAppearance(theme, accentColor: new Color32(120, 200, 240, 220), showOverflowChrome: true);
            string summary = InlineMarkup.Pill("affix", InlineMarkup.Icon("eq_s", 0.2f) + "+15% Crit")
                + " " + InlineMarkup.Pill("affix", "2-Handed")
                + "\n" + InlineMarkup.Divider(InlineDividerKind.Header)
                + "\nForged blade with stable resource pooling.";
            var content = new DescriptionContent("Starblade", summary);

            card.Bind(page, content, 420f, 12f, resetScroll: true, appearance);
            yield return null;

            var bodyBinding = InlineChrome.GetBinding(card.Body);
            Assert.That(bodyBinding, Is.Not.Null);
            int initialPool = bodyBinding.PooledPillCount;
            int initialWrappers = InlineChrome.CachedWrapperCountForTests;
            Assert.That(initialPool, Is.EqualTo(2));

            for (int i = 0; i < 10; i++)
            {
                card.Hide();
                yield return null;
                card.Bind(page, content, 420f, 12f, resetScroll: true, appearance);
                yield return null;
                Assert.That(bodyBinding.PooledPillCount, Is.EqualTo(initialPool));
                Assert.That(InlineChrome.CachedWrapperCountForTests, Is.EqualTo(initialWrappers));
                Assert.That(bodyBinding.ActivePillCount, Is.EqualTo(2));
            }

            Object.Destroy(card.gameObject);
            yield return null;

            Assert.That(InlineChrome.ActiveBindingCountForTests, Is.Zero);
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.False);
            Assert.That(InlineChrome.HasSharedPillResourcesForTests, Is.False);
            Assert.That(OverflowChrome.ActiveInstanceCountForTests, Is.Zero);
            Assert.That(OverflowChrome.HasSharedFadeTextureForTests, Is.False);
        }
    }
}
