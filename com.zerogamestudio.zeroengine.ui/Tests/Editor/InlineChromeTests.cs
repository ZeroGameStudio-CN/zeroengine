using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests.Editor
{
    public sealed class InlineChromeTests
    {
        static readonly FieldInfo TmpSettingsInstanceField =
            typeof(TMP_Settings).GetField("s_Instance", BindingFlags.Static | BindingFlags.NonPublic);

        GameObject root;
        Canvas canvas;
        TMP_Settings temporaryTmpSettings;
        TMP_FontAsset testFont;
        readonly List<UnityEngine.Object> ownedObjects = new();
        readonly List<IDisposable> ownedDisposables = new();

        [SetUp]
        public void SetUp()
        {
            InlineChrome.ForceInsideCanvasRebuildForTests = false;
            EnsureTmpSettingsForTest();
            root = new GameObject("InlineChromeTestCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var rootRect = (RectTransform)root.transform;
            rootRect.sizeDelta = new Vector2(1280f, 720f);
            testFont = CreateTestFontAsset();
            if (temporaryTmpSettings && !TMP_Settings.defaultFontAsset)
                TMP_Settings.defaultFontAsset = testFont;
        }

        [TearDown]
        public void TearDown()
        {
            InlineChrome.ForceInsideCanvasRebuildForTests = false;
            for (int i = ownedDisposables.Count - 1; i >= 0; i--)
                ownedDisposables[i]?.Dispose();
            ownedDisposables.Clear();
            if (root)
                UnityEngine.Object.DestroyImmediate(root);
            for (int i = ownedObjects.Count - 1; i >= 0; i--)
                if (ownedObjects[i])
                    UnityEngine.Object.DestroyImmediate(ownedObjects[i]);
            ownedObjects.Clear();
            if (testFont)
                UnityEngine.Object.DestroyImmediate(testFont);
            testFont = null;
            if (temporaryTmpSettings)
            {
                if (ReferenceEquals(TmpSettingsInstanceField?.GetValue(null), temporaryTmpSettings))
                    TmpSettingsInstanceField?.SetValue(null, null);
                UnityEngine.Object.DestroyImmediate(temporaryTmpSettings);
                temporaryTmpSettings = null;
            }
        }

        void EnsureTmpSettingsForTest()
        {
            if (TMP_Settings.LoadDefaultSettings() != null)
                return;
            temporaryTmpSettings = ScriptableObject.CreateInstance<TMP_Settings>();
            temporaryTmpSettings.hideFlags = HideFlags.HideAndDontSave;
            TmpSettingsInstanceField?.SetValue(null, temporaryTmpSettings);
        }

        [Test]
        public void InlineMarkup_BuildsProjectAgnosticTokensAndValidatesInput()
        {
            string pill = InlineMarkup.Pill("cost", "12 MP", padEm: 0.35f, noBreak: true);
            Assert.That(pill, Does.StartWith("<nobr><space=0.35em><link=\"ze-pill:cost\">"));
            Assert.That(pill, Does.EndWith("</link><space=0.35em></nobr>"));
            Assert.That(pill, Does.Not.Contain("pob-"));

            string breakable = InlineMarkup.Pill(null, "Long tag", padEm: 0f, noBreak: false);
            Assert.That(breakable, Is.EqualTo("<link=\"ze-pill:default\">Long tag</link>"));

            string icon = InlineMarkup.Icon("skill_cd", trailingSpaceEm: 0.2f, tint: true);
            Assert.That(icon, Is.EqualTo("<sprite name=\"skill_cd\" tint=1><space=0.2em>"));

            string header = InlineMarkup.Divider(InlineDividerKind.Header);
            string section = InlineMarkup.Divider(InlineDividerKind.Section, lineSizePercent: 80);
            Assert.That(header, Is.EqualTo("<size=56%><link=\"ze_header_rule\"> </link></size>"));
            Assert.That(section, Is.EqualTo("<size=80%><link=\"ze_section_rule\"> </link></size>"));

            Assert.Throws<ArgumentException>(() => InlineMarkup.Pill("bad\"id", "x"));
            Assert.Throws<ArgumentException>(() => InlineMarkup.Icon("bad<icon>"));
            Assert.Throws<ArgumentException>(() => InlineMarkup.Icon("   "));
        }

        [Test]
        public void SkillAndEquipmentCard_RendersPillsDividersIconsAndExplicitAccentWithoutBuffDomain()
        {
            var icons = Track(InlineProceduralSpriteAssets.CreateBuiltInTelemetryIcons(
                stacksName: "skill_charges", timerName: "skill_cd", pulseName: "skill_tick"));
            Assert.That(icons, Is.Not.Null);
            Assert.That(icons.Asset, Is.Not.Null);

            var tagStyle = new InlinePillStyle(new Color32(28, 36, 48, 226), new Color32(108, 198, 238, 160));
            var costStyle = new InlinePillStyle(new Color32(42, 26, 22, 226), new Color32(236, 152, 92, 160));
            var theme = new InlineTheme(
                pillStyles: new Dictionary<string, InlinePillStyle>
                {
                    ["tag"] = tagStyle,
                    ["cost"] = costStyle
                },
                spriteAsset: icons.Asset,
                spriteNamePrefix: "skill_");

            var source = CreateTmpLabel("CardHost", root.transform, new Vector2(420f, 320f));
            var card = DescriptionCardView.Create(source);
            var page = new DescriptionDisclosure(true);

            string title = "Fireball " + InlineMarkup.Pill("tag", "Spell");
            string summary =
                InlineMarkup.Pill("cost", InlineMarkup.Icon("skill_cd", 0.2f) + "6s") + " " +
                InlineMarkup.Pill("cost", InlineMarkup.Icon("skill_charges", 0.2f) + "2/2") + "\n" +
                InlineMarkup.Divider(InlineDividerKind.Header) + "\n" +
                "Launches a blazing orb dealing 120 fire damage.\n" +
                InlineMarkup.Divider(InlineDividerKind.Section) + "\n" +
                InlineMarkup.Pill("tag", "Ignite") + " Applies burning damage over time.";

            var accentColor = new Color32(236, 152, 92, 224);
            card.Bind(page, new DescriptionContent(title, summary),
                width: 420f, screenPadding: 12f, resetScroll: true,
                new CardAppearance(theme, accentColor: accentColor, showOverflowChrome: true));

            var bodyBinding = InlineChrome.GetBinding(card.Body);
            Assert.That(bodyBinding, Is.Not.Null);
            Assert.That(bodyBinding.ActivePillCount, Is.EqualTo(3));
            Assert.That(bodyBinding.ActiveDividerCount, Is.EqualTo(2));
            Assert.That(card.Body.spriteAsset, Is.Not.Null);
            Assert.That(card.AccentBar, Is.Not.Null);
            Assert.That(card.AccentBar.gameObject.activeSelf, Is.True);
            Assert.That((Color32)card.AccentBar.GetComponent<Image>().color, Is.EqualTo(accentColor));

            // Re-binding without accent color explicitly hides accent bar (no title-string inference).
            card.Bind(page, new DescriptionContent(title, summary),
                width: 420f, screenPadding: 12f, resetScroll: true,
                new CardAppearance(theme, accentColor: null, showOverflowChrome: false));
            Assert.That(card.AccentBar.gameObject.activeSelf, Is.False);

            // Hiding hides pills, dividers, and accent cleanly.
            card.Hide();
            Assert.That(bodyBinding.ActivePillCount, Is.Zero);
            Assert.That(bodyBinding.ActiveDividerCount, Is.Zero);

            UnityEngine.Object.DestroyImmediate(card.gameObject);
            InlineChrome.ReleaseUnusedResources();
            Assert.That(InlineChrome.ActiveBindingCountForTests, Is.Zero);
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.False);
            Assert.That(InlineChrome.HasSharedPillResourcesForTests, Is.False);
            Assert.That(OverflowChrome.ActiveInstanceCountForTests, Is.Zero);
            Assert.That(OverflowChrome.HasSharedFadeTextureForTests, Is.False);
        }

        [Test]
        public void LegacyDescriptionCardViewBind_RemainsZeroOverheadWithoutAppearance()
        {
            var source = CreateTmpLabel("LegacyHost", root.transform, new Vector2(400f, 240f));
            var card = DescriptionCardView.Create(source);
            var page = new DescriptionDisclosure();

            card.Bind(page, new DescriptionContent("Sword", "Deals 25 physical damage."));

            Assert.That(InlineChrome.GetBinding(card.Body), Is.Null);
            Assert.That(InlineChrome.ActiveBindingCountForTests, Is.Zero);
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.False);
            Assert.That(card.AccentBar, Is.Null);
            Assert.That(OverflowChrome.ActiveInstanceCountForTests, Is.Zero);

            UnityEngine.Object.DestroyImmediate(card.gameObject);
        }

        [Test]
        public void MultiLinePill_SplitsIntoOneSegmentPerWrappedLine()
        {
            var label = CreateTmpLabel("WrapLabel", root.transform, new Vector2(120f, 200f));
            label.fontSize = 24f;
            label.textWrappingMode = TextWrappingModes.Normal;

            var binding = Track(InlineChrome.Attach(label, InlineTheme.Default));
            label.text = InlineMarkup.Pill("wrap", "Alpha Beta Gamma Delta Epsilon Zeta", padEm: 0.25f, noBreak: false);
            binding.Refresh(forceMeshUpdate: true);

            Assert.That(label.textInfo.lineCount, Is.GreaterThanOrEqualTo(2));
            Assert.That(binding.ActivePillCount, Is.GreaterThanOrEqualTo(2));

            var layer = binding.PillLayerForTests.transform;
            float firstY = ((RectTransform)layer.GetChild(0)).anchoredPosition.y;
            float secondY = ((RectTransform)layer.GetChild(1)).anchoredPosition.y;
            Assert.That(Mathf.Abs(firstY - secondY), Is.GreaterThan(4f));
        }

        [Test]
        public void SpriteAsset_WrapsPreservesFallbackRestoresHandlesExternalSwapAndPrunesDestroyed()
        {
            var icons = Track(InlineProceduralSpriteAssets.CreateBuiltInTelemetryIcons(
                stacksName: "demo_s", timerName: "demo_t", pulseName: "demo_p"));
            var originalA = CreateDummySpriteAsset("OriginalSheetA");
            var externalB = CreateDummySpriteAsset("ExternalSheetB");

            var theme = new InlineTheme(spriteAsset: icons.Asset, spriteNamePrefix: "demo_");
            var label = CreateTmpLabel("SpriteLabel", root.transform, new Vector2(300f, 80f));
            label.spriteAsset = originalA;

            var binding = Track(InlineChrome.Attach(label, theme));
            string withIcon = InlineMarkup.Icon("demo_t", 0.2f) + "3.5s";

            // Prepare attaches wrapper preserving originalA in fallbacks.
            binding.Prepare(withIcon);
            Assert.That(label.spriteAsset, Is.Not.Null);
            Assert.That(label.spriteAsset, Is.Not.EqualTo(originalA));
            Assert.That(label.spriteAsset.fallbackSpriteAssets, Contains.Item(originalA));
            Assert.That(label.spriteAsset.GetSpriteIndexFromName("demo_t"), Is.GreaterThanOrEqualTo(0));
            Assert.That(InlineChrome.CachedWrapperCountForTests, Is.EqualTo(1));

            // Plain text restores exact originalA.
            binding.Prepare("Plain text");
            Assert.That(label.spriteAsset, Is.EqualTo(originalA));

            // Re-preparing reuses cached wrapper without growing cache.
            binding.Prepare(withIcon);
            Assert.That(InlineChrome.CachedWrapperCountForTests, Is.EqualTo(1));

            // External swap while managed must NOT be overwritten when transitioning to plain text or disposing.
            label.spriteAsset = externalB;
            binding.Prepare("Plain text");
            Assert.That(label.spriteAsset, Is.EqualTo(externalB));

            // Next icon text wraps externalB now and restores externalB on Dispose.
            binding.Prepare(withIcon);
            Assert.That(label.spriteAsset.fallbackSpriteAssets, Contains.Item(externalB));
            Assert.That(InlineChrome.CachedWrapperCountForTests, Is.EqualTo(2));

            // Destroying originalA prunes its dead wrapper while keeping externalB's wrapper intact.
            UnityEngine.Object.DestroyImmediate(originalA);
            InlineChrome.PruneDestroyedSpriteWrappers();
            Assert.That(InlineChrome.CachedWrapperCountForTests, Is.EqualTo(1));

            binding.Dispose();
            Assert.That(label.spriteAsset, Is.EqualTo(externalB));
            Assert.That(InlineChrome.CachedWrapperCountForTests, Is.Zero);
        }

        [Test]
        public void InsideCanvasRebuild_DefersSpriteAndChromeMutationsUntilFlush()
        {
            var icons = Track(InlineProceduralSpriteAssets.CreateBuiltInTelemetryIcons(
                stacksName: "cb_s", timerName: "cb_t", pulseName: "cb_p"));
            var original = CreateDummySpriteAsset("CanvasRebuildOrig");
            var theme = new InlineTheme(spriteAsset: icons.Asset, spriteNamePrefix: "cb_");
            var label = CreateTmpLabel("RebuildLabel", root.transform, new Vector2(360f, 140f));
            label.spriteAsset = original;

            var binding = Track(InlineChrome.Attach(label, theme));
            string rich = InlineMarkup.Pill("k", InlineMarkup.Icon("cb_s", 0.2f) + "3/5")
                + "\n" + InlineMarkup.Divider(InlineDividerKind.Header)
                + "\nBody line";
            label.text = rich;

            InlineChrome.ForceInsideCanvasRebuildForTests = true;
            binding.Prepare(rich);
            binding.Refresh(forceMeshUpdate: true);

            // Must NOT mutate spriteAsset or instantiate pill/divider layers during Canvas rebuild.
            Assert.That(label.spriteAsset, Is.EqualTo(original));
            Assert.That(binding.ActivePillCount, Is.Zero);
            Assert.That(binding.ActiveDividerCount, Is.Zero);
            Assert.That(InlineChrome.PendingCountForTests, Is.EqualTo(1));

            // Flushing outside rebuild applies sprites, pills, and dividers cleanly.
            InlineChrome.ForceInsideCanvasRebuildForTests = false;
            label.ForceMeshUpdate(false, false);
            InlineChrome.FlushPending();

            Assert.That(label.spriteAsset, Is.Not.EqualTo(original));
            Assert.That(binding.ActivePillCount, Is.EqualTo(1));
            Assert.That(binding.ActiveDividerCount, Is.EqualTo(1));
            Assert.That(InlineChrome.PendingCountForTests, Is.Zero);
        }

        [Test]
        public void ReparentingIntoLayoutGroupAndChangingLayer_SynchronizesPillLayerAndDividers()
        {
            var parentA = new GameObject("ParentA", typeof(RectTransform));
            parentA.transform.SetParent(root.transform, false);
            ((RectTransform)parentA.transform).sizeDelta = new Vector2(400f, 200f);

            var containerB = new GameObject("ContainerB", typeof(RectTransform));
            containerB.transform.SetParent(root.transform, false);
            ((RectTransform)containerB.transform).sizeDelta = new Vector2(400f, 200f);

            var layoutParentB = new GameObject("LayoutB", typeof(RectTransform), typeof(VerticalLayoutGroup));
            layoutParentB.transform.SetParent(containerB.transform, false);
            ((RectTransform)layoutParentB.transform).sizeDelta = new Vector2(400f, 200f);

            var label = CreateTmpLabel("MovingLabel", parentA.transform, new Vector2(360f, 140f));
            var binding = Track(InlineChrome.Attach(label, InlineTheme.Default));
            label.text = InlineMarkup.Pill("a", "Tag") + "\n" + InlineMarkup.Divider(InlineDividerKind.Section) + "\nNext";
            binding.Refresh(forceMeshUpdate: true);

            Assert.That(binding.PillLayerForTests.transform.parent, Is.EqualTo(parentA.transform));

            // Reparent label under a LayoutGroup and move to layer 5 (UI).
            label.transform.SetParent(layoutParentB.transform, false);
            label.gameObject.layer = 5;
            binding.Refresh(forceMeshUpdate: true);

            var pillLayer = binding.PillLayerForTests.transform;
            Assert.That(pillLayer.parent, Is.EqualTo(containerB.transform));
            Assert.That(pillLayer.GetSiblingIndex(), Is.LessThan(layoutParentB.transform.GetSiblingIndex()));
            Assert.That(pillLayer.gameObject.layer, Is.EqualTo(5));
            Assert.That(pillLayer.GetChild(0).gameObject.layer, Is.EqualTo(5));
            Assert.That(pillLayer.GetChild(0).GetChild(0).gameObject.layer, Is.EqualTo(5));

            var rule = binding.DividersForTests[0];
            Assert.That(rule.gameObject.layer, Is.EqualTo(5));
            Assert.That(rule.GetChild(0).gameObject.layer, Is.EqualTo(5));
        }

        [Test]
        public void RepeatedHideRefreshAndIdempotentDispose_KeepPoolSteadyAndLeakZeroResources()
        {
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.False);
            Assert.That(InlineChrome.HasSharedPillResourcesForTests, Is.False);

            var boundLabel = CreateTmpLabel("BoundLabel", root.transform, new Vector2(360f, 140f));
            var unboundLabel = CreateTmpLabel("UnboundLabel", root.transform, new Vector2(360f, 140f));

            var binding = Track(InlineChrome.Attach(boundLabel, InlineTheme.Default));
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.True);

            boundLabel.text = InlineMarkup.Pill("a", "One") + " " + InlineMarkup.Pill("b", "Two");
            unboundLabel.text = InlineMarkup.Pill("a", "Ignored");
            unboundLabel.ForceMeshUpdate(false, false);

            binding.Refresh(forceMeshUpdate: true);
            int steadyPool = binding.PooledPillCount;
            Assert.That(steadyPool, Is.EqualTo(2));

            for (int i = 0; i < 20; i++)
            {
                binding.Hide();
                Assert.That(binding.ActivePillCount, Is.Zero);
                binding.Refresh(forceMeshUpdate: true);
                Assert.That(binding.ActivePillCount, Is.EqualTo(2));
                Assert.That(binding.PooledPillCount, Is.EqualTo(steadyPool));
            }

            // Unbound text never acquired a pill layer.
            Assert.That(InlineChrome.GetBinding(unboundLabel), Is.Null);

            // Idempotent Dispose releases event hooks and shared resources completely.
            binding.Dispose();
            binding.Dispose();
            Assert.That(binding.IsDisposed, Is.True);
            Assert.That(InlineChrome.ActiveBindingCountForTests, Is.Zero);
            Assert.That(InlineChrome.IsTextChangedEventHookedForTests, Is.False);
            Assert.That(InlineChrome.HasSharedPillResourcesForTests, Is.False);
            Assert.That(InlineChrome.CachedWrapperCountForTests, Is.Zero);
            Assert.That(InlineChrome.HasPumpForTests, Is.False);
        }

        [Test]
        public void OverflowChrome_TracksScrollPositionFocusAndReleasesFadeTextureOnDispose()
        {
            var vpGo = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D), typeof(ScrollRect));
            vpGo.transform.SetParent(root.transform, false);
            vpGo.layer = 5;
            var vpRect = (RectTransform)vpGo.transform;
            vpRect.sizeDelta = new Vector2(300f, 120f);

            var contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(vpRect, false);
            var contentRect = (RectTransform)contentGo.transform;
            contentRect.sizeDelta = new Vector2(300f, 360f);

            var scroll = vpGo.GetComponent<ScrollRect>();
            scroll.viewport = vpRect;
            scroll.content = contentRect;
            scroll.vertical = true;
            scroll.verticalNormalizedPosition = 1f;
            Canvas.ForceUpdateCanvases();

            var style = new OverflowChromeStyle(
                trackColor: new Color32(255, 255, 255, 40),
                focusedThumbColor: new Color32(100, 200, 255, 255),
                dimmedThumbColor: new Color32(120, 120, 130, 100),
                bottomFadeColor: new Color32(10, 12, 16, 200));

            var chrome = Track(OverflowChrome.Attach(scroll, style));
            chrome.Sync(overflows: true);
            Assert.That(chrome.IsVisible, Is.True);
            Assert.That(chrome.IsBottomFadeVisible, Is.True);
            Assert.That(OverflowChrome.HasSharedFadeTextureForTests, Is.True);

            // Scrolling to bottom hides bottom fade.
            scroll.verticalNormalizedPosition = 0f;
            scroll.onValueChanged.Invoke(new Vector2(0f, 0f));
            Assert.That(chrome.IsBottomFadeVisible, Is.False);

            // Focus state updates thumb color.
            chrome.SetFocused(false);
            var thumb = vpRect.Find("OverflowScrollbarTrack/OverflowScrollbarThumb").GetComponent<Image>();
            Assert.That((Color32)thumb.color, Is.EqualTo(style.DimmedThumbColor));
            Assert.That(thumb.gameObject.layer, Is.EqualTo(5));

            // Idempotent Dispose destroys chrome and shared fade texture.
            chrome.Dispose();
            chrome.Dispose();
            Assert.That(OverflowChrome.ActiveInstanceCountForTests, Is.Zero);
            Assert.That(OverflowChrome.HasSharedFadeTextureForTests, Is.False);
        }

        TextMeshProUGUI CreateTmpLabel(string name, Transform parent, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.sizeDelta = size;
            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.font = testFont;
            tmp.fontSize = 22f;
            tmp.richText = true;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            return tmp;
        }

        TMP_FontAsset CreateTestFontAsset()
        {
            var tex = new Texture2D(64, 64, TextureFormat.Alpha8, false)
            {
                name = "InlineChromeTestFontAtlas",
                hideFlags = HideFlags.HideAndDontSave
            };
            var shader = Shader.Find("TextMeshPro/Mobile/Distance Field") ?? Shader.Find("UI/Default");
            var mat = new Material(shader)
            {
                name = "InlineChromeTestFontMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            mat.SetTexture(ShaderUtilities.ID_MainTex, tex);

            var asset = ScriptableObject.CreateInstance<TMP_FontAsset>();
            asset.name = "InlineChromeTestFont";
            asset.hideFlags = HideFlags.HideAndDontSave;
            const BindingFlags nonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(TMP_Asset).GetField("m_Version", nonPublicInstance)?.SetValue(asset, "1.1.0");
            typeof(TMP_FontAsset).GetField("m_AtlasWidth", nonPublicInstance)?.SetValue(asset, 64);
            typeof(TMP_FontAsset).GetField("m_AtlasHeight", nonPublicInstance)?.SetValue(asset, 64);
            typeof(TMP_FontAsset).GetField("m_AtlasPadding", nonPublicInstance)?.SetValue(asset, 1);
            asset.atlasPopulationMode = AtlasPopulationMode.Static;
            asset.atlasTextures = new[] { tex };
            asset.material = mat;
            asset.hashCode = TMP_TextUtilities.GetSimpleHashCode(asset.name);
            asset.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(mat.name);
            var face = new FaceInfo
            {
                familyName = "InlineChromeTest",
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

            ownedObjects.Add(tex);
            ownedObjects.Add(mat);
            return asset;
        }

        TMP_SpriteAsset CreateDummySpriteAsset(string name)
        {
            var tex = new Texture2D(16, 16, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            var shader = Shader.Find("TextMeshPro/Sprite") ?? Shader.Find("UI/Default");
            var mat = new Material(shader) { name = name + "_Mat", hideFlags = HideFlags.HideAndDontSave };
            var asset = ScriptableObject.CreateInstance<TMP_SpriteAsset>();
            asset.name = name;
            asset.hideFlags = HideFlags.HideAndDontSave;
            InlineProceduralSpriteAssets.InitializeVersion(asset);
            asset.spriteSheet = tex;
            asset.material = mat;
            asset.hashCode = TMP_TextUtilities.GetSimpleHashCode(asset.name);
            asset.materialHashCode = TMP_TextUtilities.GetSimpleHashCode(mat.name);
            var glyph = new TMP_SpriteGlyph(0u, new GlyphMetrics(16, 16, 0, 14, 16), new GlyphRect(0, 0, 16, 16), 1f, 0);
            asset.spriteGlyphTable.Add(glyph);
            asset.spriteCharacterTable.Add(new TMP_SpriteCharacter(0xFFFEu, asset, glyph) { name = "custom_" + name, scale = 1f });
            asset.UpdateLookupTables();
            ownedObjects.Add(tex);
            ownedObjects.Add(mat);
            ownedObjects.Add(asset);
            return asset;
        }

        T Track<T>(T disposable) where T : IDisposable
        {
            if (disposable != null)
                ownedDisposables.Add(disposable);
            return disposable;
        }
    }
}
