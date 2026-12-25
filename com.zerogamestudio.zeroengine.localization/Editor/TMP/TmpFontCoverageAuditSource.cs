using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEditor;
using ZeroEngine.Localization.Editor;

namespace ZeroEngine.Localization.Tmp.Editor
{
    /// <summary>Zero-glue Editor bootstrap automatically wiring project <see cref="TmpFontLocaleConfig"/> into Gate 10.</summary>
    [InitializeOnLoad]
    internal static class TmpFontCoverageAutoWire
    {
        static TmpFontCoverageAutoWire()
        {
            LocalizationAuditService.RegisterAutoContributor(contrib =>
            {
                if (contrib.DefaultFontCoverageSource != null) return;
                string[] guids = AssetDatabase.FindAssets("t:TmpFontLocaleConfig");
                if (guids == null || guids.Length == 0) return;
                var cfg = AssetDatabase.LoadAssetAtPath<TmpFontLocaleConfig>(AssetDatabase.GUIDToAssetPath(guids[0]));
                if (cfg != null) contrib.DefaultFontCoverageSource = new TmpFontCoverageAuditSource(cfg);
            });
        }
    }

    /// <summary>Bridges <see cref="TmpFontLocaleConfig"/> and <see cref="TmpFontCoverageValidator"/> directly into Gate 10.</summary>
    public sealed class TmpFontCoverageAuditSource : IFontCoverageAuditSource
    {
        private readonly TmpFontLocaleConfig _config;
        private readonly TmpFontAtlasBudget? _releaseBudget;
        private readonly string _placeholderAssetPath;

        public TmpFontCoverageAuditSource(TmpFontLocaleConfig config, TmpFontAtlasBudget? releaseBudget = null, string placeholderAssetPath = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _releaseBudget = releaseBudget;
            _placeholderAssetPath = placeholderAssetPath;
        }

        public void ValidateFontCoverage(IReadOnlyDictionary<string, IReadOnlyList<string>> textsByLocale, ICollection<LocalizationAuditFinding> findings)
        {
            if (_config == null || textsByLocale == null || findings == null) return;

            foreach (var pair in textsByLocale)
            {
                string locale = LocaleId.Normalize(pair.Key);
                if (pair.Value == null || pair.Value.Count == 0) continue;
                if (!_config.TryGetRoute(locale, out var route) || !route.IsValid)
                {
                    findings.Add(new LocalizationAuditFinding(LocalizationAuditSeverity.Error, LocalizationAuditGateId.FontCoverage, "font-route-missing", _config.name, "FontRoute", locale, $"No valid TMP font route configured for [{locale}]."));
                    continue;
                }

                if (_releaseBudget.HasValue)
                {
                    var blockers = new List<string>();
                    TmpFontGovernanceRules.ValidateReleasePrimaryFont(locale, route.Font, _releaseBudget.Value, _placeholderAssetPath, blockers);
                    foreach (var b in blockers)
                        findings.Add(new LocalizationAuditFinding(LocalizationAuditSeverity.Error, LocalizationAuditGateId.FontCoverage, "font-atlas-governance", _config.name, route.Font.name, locale, b));
                }

                var fallbacks = route.Fallbacks != null ? route.Fallbacks.Where(f => f.Font != null).Select(f => f.Font).ToList() : null;
                uint[] missing = TmpFontCoverageValidator.FindMissingCharacters(route.Font, fallbacks, pair.Value);
                if (missing.Length > 0)
                {
                    string sample = string.Join(" ", missing.Take(12).Select(cp => $"U+{cp:X4}({char.ConvertFromUtf32((int)cp)})"));
                    findings.Add(new LocalizationAuditFinding(LocalizationAuditSeverity.Error, LocalizationAuditGateId.FontCoverage, "font-missing-glyphs", _config.name, route.Font.name, locale, $"Font '{route.Font.name}' is missing {missing.Length} glyph(s) for [{locale}]: {sample}"));
                }
            }
        }
    }
}
