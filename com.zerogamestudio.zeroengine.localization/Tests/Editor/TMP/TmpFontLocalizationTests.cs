using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Localization.Tmp;
using ZeroEngine.Localization.Tmp.Editor;
using Object = UnityEngine.Object;

namespace ZeroEngine.Localization.Tmp.Tests
{
    public sealed class TmpFontLocalizationTests
    {
        private readonly List<Object> _owned = new List<Object>();
        private string _tempFolder;

        [SetUp]
        public void SetUp()
        {
            TmpFontRouteRegistry.ResetForTests();
            LocalizedTmpFontRouter.ResolveFontForTests = null;
            _tempFolder = "Assets/_TempZeTmpFontTests_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Directory.CreateDirectory(_tempFolder);
            AssetDatabase.Refresh();
        }

        [TearDown]
        public void TearDown()
        {
            TmpFontRouteRegistry.ResetForTests();
            LocalizedTmpFontRouter.ResolveFontForTests = null;
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i] != null && !EditorUtility.IsPersistent(_owned[i]))
                    Object.DestroyImmediate(_owned[i]);
            }
            _owned.Clear();

            if (!string.IsNullOrEmpty(_tempFolder) && AssetDatabase.IsValidFolder(_tempFolder))
                AssetDatabase.DeleteAsset(_tempFolder);
            AssetDatabase.Refresh();
        }

        [Test]
        public void LocaleConfig_ResolvesExactUniquePrefixAndDefaultFallback()
        {
            var config = Own(ScriptableObject.CreateInstance<TmpFontLocaleConfig>());
            var defaultFont = Own(ScriptableObject.CreateInstance<TMP_FontAsset>());
            var zhCn = Own(ScriptableObject.CreateInstance<TMP_FontAsset>());
            var zhTw = Own(ScriptableObject.CreateInstance<TMP_FontAsset>());
            var enUs = Own(ScriptableObject.CreateInstance<TMP_FontAsset>());
            config.Configure(
                defaultFont,
                "font.primary.default",
                Array.Empty<TmpFontFallbackEntry>(),
                new[]
                {
                    new TmpFontLocaleEntry("zh-CN", "font.primary.zh-cn", zhCn, Array.Empty<TmpFontFallbackEntry>()),
                    new TmpFontLocaleEntry("zh-TW", "font.primary.zh-tw", zhTw, Array.Empty<TmpFontFallbackEntry>()),
                    new TmpFontLocaleEntry("en-US", "font.primary.en-us", enUs, Array.Empty<TmpFontFallbackEntry>()),
                });

            Assert.That(config.GetFontForLocale("zh-CN"), Is.SameAs(zhCn));
            Assert.That(config.GetFontForLocale("en-GB"), Is.SameAs(enUs));
            Assert.That(config.GetFontForLocale("zh-HK"), Is.SameAs(defaultFont), "Ambiguous language prefix must fall back to default.");
            Assert.That(config.GetFontForLocale("ko-KR"), Is.SameAs(defaultFont));
        }

        [Test]
        public void RouteRegistry_EnforcesSingleOwnerAndNotifiesListeners()
        {
            var ownerA = new object();
            var ownerB = new object();
            var configA = Own(ScriptableObject.CreateInstance<TmpFontLocaleConfig>());
            var configB = Own(ScriptableObject.CreateInstance<TmpFontLocaleConfig>());

            int notifications = 0;
            Action handler = () => notifications++;
            TmpFontRouteRegistry.ConfigChanged += handler;
            try
            {
                Assert.That(TmpFontRouteRegistry.TryRegister(ownerA, configA), Is.True);
                Assert.That(TmpFontRouteRegistry.TryRegister(ownerB, configB), Is.False);
                Assert.That(TmpFontRouteRegistry.Current, Is.SameAs(configA));

                TmpFontRouteRegistry.Unregister(ownerB);
                Assert.That(TmpFontRouteRegistry.Current, Is.SameAs(configA));

                TmpFontRouteRegistry.Unregister(ownerA);
                Assert.That(TmpFontRouteRegistry.Current, Is.Null);
                Assert.That(notifications, Is.EqualTo(2));
            }
            finally
            {
                TmpFontRouteRegistry.ConfigChanged -= handler;
            }
        }

        [Test]
        public void GovernanceRules_EnforceStaticAtlasBudgetAndFallbackTable()
        {
            var primary = Own(ScriptableObject.CreateInstance<TMP_FontAsset>());
            var fallback = Own(ScriptableObject.CreateInstance<TMP_FontAsset>());
            primary.atlasPopulationMode = AtlasPopulationMode.Dynamic;

            var blockers = new List<string>();
            var budget = new TmpFontAtlasBudget(2048, 2048, 4, requireStaticAtlasForRelease: true);
            TmpFontGovernanceRules.ValidateReleasePrimaryFont("zh-CN", primary, budget, null, blockers);
            TmpFontGovernanceRules.ValidateFallbackBinding("zh-CN", primary, "font.fallback.emoji", fallback, release: true, blockers);

            Assert.That(blockers.Any(b => b.Contains("static atlas for Release", StringComparison.Ordinal)), Is.True);
            Assert.That(blockers.Any(b => b.Contains("does not include fallback", StringComparison.Ordinal)), Is.True);

            primary.atlasPopulationMode = AtlasPopulationMode.Static;
            TmpFontAssetTools.EnsureFallbackFont(primary, fallback);
            blockers.Clear();
            TmpFontGovernanceRules.ValidateReleasePrimaryFont("zh-CN", primary, budget, null, blockers);
            TmpFontGovernanceRules.ValidateFallbackBinding("zh-CN", primary, "font.fallback.emoji", fallback, release: true, blockers);
            Assert.That(blockers, Is.Empty);
        }

        [Test]
        public void CoverageValidator_ExtractsVisibleCharactersAndIgnoresRichTextTags()
        {
            var chars = TmpFontCoverageValidator.ExtractVisibleCharacters("<color=#fff>Hello\t\n世界!</color>");
            Assert.That(chars.Contains('H'), Is.True);
            Assert.That(chars.Contains('世'), Is.True);
            Assert.That(chars.Contains('<'), Is.False);
            Assert.That(chars.Contains(' '), Is.False);
        }

        [Test]
        public void StaticFontBuilder_CreatesUpdatesDetachesSourceAndValidatesCoverage()
        {
            string osFont = ResolveSystemTtfPath();
            if (string.IsNullOrEmpty(osFont))
            {
                Assert.Pass("No system TrueType font available on this runner.");
                return;
            }

            string assetPath = $"{_tempFolder}/BakedStaticFont.asset";
            var created = TmpFontAssetTools.CreateOrUpdateStaticFontAssetFromFile(
                osFont,
                0,
                assetPath,
                "ABC123",
                pointSize: 32,
                padding: 4,
                atlasWidth: 256,
                atlasHeight: 256,
                enableMultiAtlas: false,
                clearSourceReferences: true);

            Assert.That(created, Is.Not.Null);
            string firstGuid = AssetDatabase.AssetPathToGUID(assetPath);
            Assert.That(created.atlasPopulationMode, Is.EqualTo(AtlasPopulationMode.Static));
            Assert.That(created.sourceFontFile, Is.Null);
            Assert.That(TmpFontCoverageValidator.FindMissingCharacters(created, null, new[] { "ABC123" }), Is.Empty);
            Assert.That(TmpFontCoverageValidator.FindMissingCharacters(created, null, new[] { "Z" }), Is.Not.Empty);

            var updated = TmpFontAssetTools.CreateOrUpdateStaticFontAssetFromFile(
                osFont,
                0,
                assetPath,
                "ABC123Z",
                pointSize: 32,
                padding: 4,
                atlasWidth: 256,
                atlasHeight: 256,
                enableMultiAtlas: false,
                clearSourceReferences: true);

            Assert.That(updated, Is.Not.Null);
            Assert.That(AssetDatabase.AssetPathToGUID(assetPath), Is.EqualTo(firstGuid), "Updating static font must preserve asset GUID.");
            Assert.That(TmpFontCoverageValidator.FindMissingCharacters(updated, null, new[] { "ABC123Z" }), Is.Empty);
        }

        [Test]
        public void AuditSource_ReportsMissingGlyphsThroughUnifiedLocalizationGate()
        {
            string osFont = ResolveSystemTtfPath();
            if (string.IsNullOrEmpty(osFont))
                Assert.Ignore("No system TTF font available on this runner.");

            string assetPath = _tempFolder + "/AuditGateFont.asset";
            var staticFont = TmpFontAssetTools.CreateOrUpdateStaticFontAssetFromFile(
                osFont, 0, assetPath, "ABC", 32, 4, 256, 256, enableMultiAtlas: false, clearSourceReferences: true);
            Assert.That(staticFont, Is.Not.Null);

            var config = Own(ScriptableObject.CreateInstance<TmpFontLocaleConfig>());
            config.Configure(
                staticFont, "font.primary.default", Array.Empty<TmpFontFallbackEntry>(),
                new[] { new TmpFontLocaleEntry("en-US", "font.primary.en", staticFont, Array.Empty<TmpFontFallbackEntry>()) });

            var table = new InMemoryLocalizationTable("UI", new[] { "en-US" }, new[]
            {
                new LocalizationEntryRecord("Greeting", new Dictionary<string, string> { ["en-US"] = "ABCZ" })
            });
            var manifest = new LocalizationAuditManifest
            {
                ReferenceLocale = "en-US",
                ReleaseLocales = new List<string> { "en-US" },
                EnabledGates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { LocalizationAuditGateId.FontCoverage }
            };

            var report = LocalizationAuditRunner.Run(manifest, new LocalizationAuditInput
            {
                RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { table }, new[] { "en-US" }, "en-US"),
                FontCoverageSource = new TmpFontCoverageAuditSource(config)
            });

            Assert.That(report.HasBlockingErrors, Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "font-missing-glyphs" && f.Locale == "en-US"), Is.True);
        }

        [Test]
        public void LocalizedTmpText_AutoUpdatesTextArgumentsAndFontOnLocaleChange()
        {
            RuntimeLocalizationHub.ResetForTests();
            try
            {
                var table = new InMemoryLocalizationTable(
                    "UI",
                    new[] { "zh-CN", "zh-TW", "en-US" },
                    new[]
                    {
                        new LocalizationEntryRecord("Score", new Dictionary<string, string>
                        {
                            ["zh-CN"] = "分数: {0}",
                            ["zh-TW"] = "分數: {0}",
                            ["en-US"] = "Score: {0}"
                        })
                    });
                RuntimeLocalizationHub.Configure(new InMemoryLocalizationCatalog(new[] { table }, new[] { "zh-CN", "zh-TW", "en-US" }, "zh-CN"));

                string osFont = ResolveSystemTtfPath();
                TMP_FontAsset fontEn = null;
                TMP_FontAsset fontTw = null;
                if (!string.IsNullOrEmpty(osFont))
                {
                    fontEn = TmpFontAssetTools.CreateOrUpdateStaticFontAssetFromFile(
                        osFont, 0, _tempFolder + "/LocalizedTmpFontEn.asset", "Score:0123456789 ", 32, 4, 256, 256, enableMultiAtlas: false, clearSourceReferences: true);
                    fontTw = TmpFontAssetTools.CreateOrUpdateStaticFontAssetFromFile(
                        osFont, 0, _tempFolder + "/LocalizedTmpFontTw.asset", "Score:0123456789 ", 32, 4, 256, 256, enableMultiAtlas: false, clearSourceReferences: true);
                    var config = Own(ScriptableObject.CreateInstance<TmpFontLocaleConfig>());
                    config.Configure(
                        fontEn, "default", Array.Empty<TmpFontFallbackEntry>(),
                        new[]
                        {
                            new TmpFontLocaleEntry("en-US", "en", fontEn, Array.Empty<TmpFontFallbackEntry>()),
                            new TmpFontLocaleEntry("zh-TW", "tw", fontTw, Array.Empty<TmpFontFallbackEntry>())
                        });
                    TmpFontRouteRegistry.TryRegister(this, config);
                }

                var go = Own(new GameObject("LocalizedTmpTest"));
                var tmp = go.AddComponent<TextMeshProUGUI>();
                var binder = go.AddComponent<LocalizedTmpText>();
                binder.Bind();

                RuntimeLocalizationHub.SetLocale("en-US");
                binder.SetKey("UI", "Score", 42);
                Assert.That(tmp.text, Is.EqualTo("Score: 42"));
                if (fontEn != null)
                    Assert.That(tmp.font, Is.SameAs(fontEn));

                RuntimeLocalizationHub.SetLocale("zh-TW");
                Assert.That(tmp.text, Is.EqualTo("分數: 42"));
                if (fontTw != null)
                    Assert.That(tmp.font, Is.SameAs(fontTw));

                binder.Unbind();
                RuntimeLocalizationHub.SetLocale("zh-CN");
                Assert.That(tmp.text, Is.EqualTo("分數: 42"), "Unbound LocalizedTmpText must stop reacting to locale changes.");
            }
            finally
            {
                TmpFontRouteRegistry.Unregister(this);
                RuntimeLocalizationHub.ResetForTests();
            }
        }

        private static string ResolveSystemTtfPath()
        {
            string winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (!string.IsNullOrEmpty(winFonts) && Directory.Exists(winFonts))
            {
                foreach (string name in new[] { "arial.ttf", "segoeui.ttf", "consola.ttf", "tahoma.ttf" })
                {
                    string candidate = Path.Combine(winFonts, name);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            return null;
        }

        private T Own<T>(T value) where T : Object
        {
            if (value != null)
                _owned.Add(value);
            return value;
        }
    }
}
