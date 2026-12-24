using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Description.Unity
{
    /// <summary>Serialized presentation rule for one surface + disclosure tier inside a DescriptionProfileAsset.</summary>
    [Serializable]
    public sealed class DescriptionProfileRule
    {
        public string SurfaceId = "*";
        public DescriptionTier Tier = DescriptionTier.Summary;
        public string PolicyId = "default";
        public string ChipDisplayMode = ChipDisplayModeIds.FullPills;
        public List<string> AllowedChipGroups = new List<string> { "scaling", "damage", "synergy", "build-tag", "risk" };
        public List<string> MandatoryChipGroups = new List<string> { "risk" };
        public int MaxChips = 8;
        public bool MatchedBuildTagsOnly;
        public int MaxMatchedBuildTags = 4;
        public string NumberDisplayMode = NumberDisplayModeIds.LiveOnly;
        public string MissingValueFallback = MissingValueFallbackIds.Formula;
        public List<string> AllowedSectionCategories = new List<string>();
        public int MaxSections = 6;
        public int MaxRowsPerSection = 8;
        public bool IncludeGlossary = true;
        public List<string> AllowedGlossaryNamespaces = new List<string>();
        public bool IncludeBasicReferenceGlossary = true;
        public int MaxGlossaryEntries = 8;
        public int MaxGlossaryDepth = 3;
        public bool ComputeBreakdownDetails = true;
        public bool ComputeBuildSources = true;
        public bool ComputeDependencyAudit;
        public bool ShowGlossaryTypeBadges = true;
        public bool ShowDividerWhenNoDetails = true;

        public DescriptionPresentationPolicy ToPolicy() =>
            new DescriptionPresentationPolicy(
                policyId: PolicyId,
                tier: Tier,
                chipDisplayMode: ChipDisplayMode,
                allowedChipGroups: AllowedChipGroups,
                mandatoryChipGroups: MandatoryChipGroups,
                maxChips: MaxChips,
                matchedBuildTagsOnly: MatchedBuildTagsOnly,
                maxMatchedBuildTags: MaxMatchedBuildTags,
                numberDisplayMode: NumberDisplayMode,
                missingValueFallback: MissingValueFallback,
                allowedSectionCategories: AllowedSectionCategories,
                maxSections: MaxSections,
                maxRowsPerSection: MaxRowsPerSection,
                includeGlossary: IncludeGlossary,
                allowedGlossaryNamespaces: AllowedGlossaryNamespaces,
                includeBasicReferenceGlossary: IncludeBasicReferenceGlossary,
                maxGlossaryEntries: MaxGlossaryEntries,
                maxGlossaryDepth: MaxGlossaryDepth,
                computeBreakdownDetails: ComputeBreakdownDetails,
                computeBuildSources: ComputeBuildSources,
                computeDependencyAudit: ComputeDependencyAudit,
                showGlossaryTypeBadges: ShowGlossaryTypeBadges,
                showDividerWhenNoDetails: ShowDividerWhenNoDetails);

        public static DescriptionProfileRule FromPolicy(string surfaceId, DescriptionPresentationPolicy policy) =>
            new DescriptionProfileRule
            {
                SurfaceId = string.IsNullOrWhiteSpace(surfaceId) ? "*" : surfaceId.Trim(),
                Tier = policy.Tier,
                PolicyId = policy.PolicyId,
                ChipDisplayMode = policy.ChipDisplayMode,
                AllowedChipGroups = new List<string>(policy.AllowedChipGroups),
                MandatoryChipGroups = new List<string>(policy.MandatoryChipGroups),
                MaxChips = policy.MaxChips,
                MatchedBuildTagsOnly = policy.MatchedBuildTagsOnly,
                MaxMatchedBuildTags = policy.MaxMatchedBuildTags,
                NumberDisplayMode = policy.NumberDisplayMode,
                MissingValueFallback = policy.MissingValueFallback,
                AllowedSectionCategories = new List<string>(policy.AllowedSectionCategories),
                MaxSections = policy.MaxSections,
                MaxRowsPerSection = policy.MaxRowsPerSection,
                IncludeGlossary = policy.IncludeGlossary,
                AllowedGlossaryNamespaces = new List<string>(policy.AllowedGlossaryNamespaces),
                IncludeBasicReferenceGlossary = policy.IncludeBasicReferenceGlossary,
                MaxGlossaryEntries = policy.MaxGlossaryEntries,
                MaxGlossaryDepth = policy.MaxGlossaryDepth,
                ComputeBreakdownDetails = policy.ComputeBreakdownDetails,
                ComputeBuildSources = policy.ComputeBuildSources,
                ComputeDependencyAudit = policy.ComputeDependencyAudit,
                ShowGlossaryTypeBadges = policy.ShowGlossaryTypeBadges,
                ShowDividerWhenNoDetails = policy.ShowDividerWhenNoDetails
            };
    }

    /// <summary>
    /// Zero-code game/surface presentation preset asset. Switch one asset to turn a restrained
    /// Action Roguelike tooltip into a full Loot-ARPG or Inspector breakdown without touching domain code.
    /// </summary>
    [CreateAssetMenu(fileName = "DescriptionProfile", menuName = "ZeroEngine/Description/Profile Asset")]
    public sealed class DescriptionProfileAsset : ScriptableObject
    {
        public string ProfileId = "default";
        public List<DescriptionProfileRule> Rules = new List<DescriptionProfileRule>();

        private Dictionary<string, DescriptionPresentationPolicy> _cache;

        private void OnEnable() => InvalidateCache();
        private void OnValidate() => InvalidateCache();
        public void InvalidateCache() => _cache = null;

        public DescriptionPresentationPolicy ResolvePolicy(string surfaceId, DescriptionTier tier)
        {
            EnsureCache();
            string surf = string.IsNullOrWhiteSpace(surfaceId) ? "*" : surfaceId.Trim();
            if (_cache.TryGetValue(BuildKey(surf, tier), out var exact))
                return exact;
            if (_cache.TryGetValue(BuildKey("*", tier), out var tierFallback))
                return tierFallback;
            if (_cache.TryGetValue(BuildKey(surf, DescriptionTier.Summary), out var surfFallback))
                return surfFallback;
            return tier >= DescriptionTier.Inspector
                ? DescriptionPresentationPolicy.CreateInspectorFull()
                : (tier >= DescriptionTier.Detail
                    ? DescriptionPresentationPolicy.CreateLootArpgFull()
                    : DescriptionPresentationPolicy.CreateActionRoguelikeSummary());
        }

        private void EnsureCache()
        {
            if (_cache != null) return;
            _cache = new Dictionary<string, DescriptionPresentationPolicy>(StringComparer.OrdinalIgnoreCase);
            if (Rules == null) return;
            for (int i = 0; i < Rules.Count; i++)
            {
                var r = Rules[i];
                if (r == null) continue;
                _cache[BuildKey(r.SurfaceId, r.Tier)] = r.ToPolicy();
            }
        }

        private static string BuildKey(string surfaceId, DescriptionTier tier) =>
            $"{(string.IsNullOrWhiteSpace(surfaceId) ? "*" : surfaceId.Trim())}#{(int)tier}";

        public static DescriptionProfileAsset CreateActionRoguelikeDefault()
        {
            var asset = CreateInstance<DescriptionProfileAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.ProfileId = "POB_ActionRoguelike_Default";
            asset.Rules = new List<DescriptionProfileRule>
            {
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateActionRoguelikeSummary(false)),
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateActionRoguelikeDetail(false)),
                DescriptionProfileRule.FromPolicy("handbook", DescriptionPresentationPolicy.CreateActionRoguelikeSummary(true)),
                DescriptionProfileRule.FromPolicy("handbook", DescriptionPresentationPolicy.CreateActionRoguelikeDetail(true)),
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateInspectorFull())
            };
            asset.InvalidateCache();
            return asset;
        }

        public static DescriptionProfileAsset CreateActionRoguelikeDetailedNumbers()
        {
            var asset = CreateInstance<DescriptionProfileAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.ProfileId = "POB_ActionRoguelike_DetailedNumbers";
            asset.Rules = new List<DescriptionProfileRule>
            {
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateActionRoguelikeSummary(false)),
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateActionRoguelikeDetailedNumbers(false)),
                DescriptionProfileRule.FromPolicy("handbook", DescriptionPresentationPolicy.CreateActionRoguelikeSummary(true)),
                DescriptionProfileRule.FromPolicy("handbook", DescriptionPresentationPolicy.CreateActionRoguelikeDetailedNumbers(true)),
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateInspectorFull())
            };
            asset.InvalidateCache();
            return asset;
        }

        public static DescriptionProfileAsset CreateLootArpgFull()
        {
            var asset = CreateInstance<DescriptionProfileAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.ProfileId = "Preset_LootArpg_Full";
            var summary = new DescriptionPresentationPolicy(
                policyId: "loot-arpg.summary",
                tier: DescriptionTier.Summary,
                chipDisplayMode: ChipDisplayModeIds.FullPills,
                allowedChipGroups: new[] { "scaling", "damage", "synergy", "build-tag", "risk" },
                mandatoryChipGroups: new[] { "risk" },
                maxChips: 8,
                matchedBuildTagsOnly: false,
                maxMatchedBuildTags: 4,
                numberDisplayMode: NumberDisplayModeIds.BaseAndLive,
                missingValueFallback: MissingValueFallbackIds.Formula,
                allowedSectionCategories: Array.Empty<string>(),
                maxSections: 0,
                maxRowsPerSection: 0,
                includeGlossary: false,
                maxGlossaryEntries: 0,
                maxGlossaryDepth: 0,
                computeBreakdownDetails: false,
                computeBuildSources: false);

            asset.Rules = new List<DescriptionProfileRule>
            {
                DescriptionProfileRule.FromPolicy("*", summary),
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateLootArpgFull()),
                DescriptionProfileRule.FromPolicy("*", DescriptionPresentationPolicy.CreateInspectorFull())
            };
            asset.InvalidateCache();
            return asset;
        }

        public static DescriptionProfileAsset CreateInspectorFull()
        {
            var asset = CreateInstance<DescriptionProfileAsset>();
            asset.hideFlags = HideFlags.HideAndDontSave;
            asset.ProfileId = "Preset_Inspector_Full";
            var insp = DescriptionPresentationPolicy.CreateInspectorFull();
            asset.Rules = new List<DescriptionProfileRule>
            {
                DescriptionProfileRule.FromPolicy("*", insp)
            };
            asset.InvalidateCache();
            return asset;
        }
    }
}
