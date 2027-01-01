using System;
using System.Collections.Generic;

namespace ZeroEngine.Description
{
    /// <summary>Four progressive disclosure tiers independent of data source (ProjectionMode).</summary>
    public enum DescriptionTier
    {
        Glance = 0,
        Summary = 1,
        Detail = 2,
        Inspector = 3
    }

    /// <summary>Semantic importance used by PresentationPolicy to suppress trivial reference entries.</summary>
    public enum GlossarySalience
    {
        Standard = 0,
        KeyMechanic = 1,
        BasicReference = 2
    }

    public static class ChipDisplayModeIds
    {
        public const string Hidden = "hidden";
        public const string InlineText = "inline-text";
        public const string CompactPills = "compact-pills";
        public const string FullPills = "full-pills";
    }

    public static class NumberDisplayModeIds
    {
        public const string LiveOnly = "live-only";
        public const string BaseAndLive = "base-and-live";
        public const string Delta = "delta";
        public const string Formula = "formula";
    }

    public static class MissingValueFallbackIds
    {
        public const string Dash = "dash";
        public const string Formula = "formula";
        public const string Hide = "hide";
    }

    public static class SectionCategoryIds
    {
        public const string KeyDifference = "key-diff";
        public const string ActionBreakdown = "action-breakdown";
        public const string BuildSources = "build-sources";
        public const string FormulaBreakdown = "formula-breakdown";
        public const string BuffState = "buff-state";
        public const string DependencyAudit = "dependency-audit";
    }

    /// <summary>
    /// Immutable presentation policy governing what slices a surface exposes and what expensive
    /// computations (breakdown formulas, build-source traversal, transitive glossary) projectors can
    /// lazily skip. Never overrides safety/mod constraints (e.g. MandatoryChipGroups).
    /// </summary>
    public sealed class DescriptionPresentationPolicy
    {
        public static readonly DescriptionPresentationPolicy DefaultFull = CreateLootArpgFull();

        public DescriptionPresentationPolicy(
            string policyId,
            DescriptionTier tier,
            string chipDisplayMode = ChipDisplayModeIds.FullPills,
            IReadOnlyList<string> allowedChipGroups = null,
            IReadOnlyList<string> mandatoryChipGroups = null,
            int maxChips = 8,
            bool matchedBuildTagsOnly = false,
            int maxMatchedBuildTags = 4,
            string numberDisplayMode = NumberDisplayModeIds.LiveOnly,
            string missingValueFallback = MissingValueFallbackIds.Formula,
            IReadOnlyList<string> allowedSectionCategories = null,
            int maxSections = 6,
            int maxRowsPerSection = 8,
            bool includeGlossary = true,
            IReadOnlyList<string> allowedGlossaryNamespaces = null,
            bool includeBasicReferenceGlossary = true,
            int maxGlossaryEntries = 8,
            int maxGlossaryDepth = 3,
            bool computeBreakdownDetails = true,
            bool computeBuildSources = true,
            bool computeDependencyAudit = false,
            bool showGlossaryTypeBadges = true,
            bool showDividerWhenNoDetails = true)
        {
            PolicyId = string.IsNullOrWhiteSpace(policyId) ? "default" : policyId.Trim();
            Tier = tier;
            ChipDisplayMode = string.IsNullOrWhiteSpace(chipDisplayMode) ? ChipDisplayModeIds.FullPills : chipDisplayMode.Trim();
            AllowedChipGroups = allowedChipGroups ?? Array.Empty<string>();
            MandatoryChipGroups = mandatoryChipGroups ?? new[] { "risk" };
            MaxChips = Math.Max(0, maxChips);
            MatchedBuildTagsOnly = matchedBuildTagsOnly;
            MaxMatchedBuildTags = Math.Max(0, maxMatchedBuildTags);
            NumberDisplayMode = string.IsNullOrWhiteSpace(numberDisplayMode) ? NumberDisplayModeIds.LiveOnly : numberDisplayMode.Trim();
            MissingValueFallback = string.IsNullOrWhiteSpace(missingValueFallback) ? MissingValueFallbackIds.Dash : missingValueFallback.Trim();
            AllowedSectionCategories = allowedSectionCategories ?? Array.Empty<string>();
            MaxSections = Math.Max(0, maxSections);
            MaxRowsPerSection = Math.Max(0, maxRowsPerSection);
            IncludeGlossary = includeGlossary;
            AllowedGlossaryNamespaces = allowedGlossaryNamespaces ?? Array.Empty<string>();
            IncludeBasicReferenceGlossary = includeBasicReferenceGlossary;
            MaxGlossaryEntries = Math.Max(0, maxGlossaryEntries);
            MaxGlossaryDepth = Math.Max(0, maxGlossaryDepth);
            ComputeBreakdownDetails = computeBreakdownDetails;
            ComputeBuildSources = computeBuildSources;
            ComputeDependencyAudit = computeDependencyAudit;
            ShowGlossaryTypeBadges = showGlossaryTypeBadges;
            ShowDividerWhenNoDetails = showDividerWhenNoDetails;
        }

        public string PolicyId { get; }
        public DescriptionTier Tier { get; }
        public string ChipDisplayMode { get; }
        public IReadOnlyList<string> AllowedChipGroups { get; }
        public IReadOnlyList<string> MandatoryChipGroups { get; }
        public int MaxChips { get; }
        public bool MatchedBuildTagsOnly { get; }
        public int MaxMatchedBuildTags { get; }
        public string NumberDisplayMode { get; }
        public string MissingValueFallback { get; }
        public IReadOnlyList<string> AllowedSectionCategories { get; }
        public int MaxSections { get; }
        public int MaxRowsPerSection { get; }
        public bool IncludeGlossary { get; }
        public IReadOnlyList<string> AllowedGlossaryNamespaces { get; }
        public bool IncludeBasicReferenceGlossary { get; }
        public int MaxGlossaryEntries { get; }
        public int MaxGlossaryDepth { get; }
        public bool ComputeBreakdownDetails { get; }
        public bool ComputeBuildSources { get; }
        public bool ComputeDependencyAudit { get; }
        public bool ShowGlossaryTypeBadges { get; }
        public bool ShowDividerWhenNoDetails { get; }

        public bool IsMandatoryChipGroup(string groupId) => ContainsIgnoreCase(MandatoryChipGroups, groupId);

        public bool AllowsChipGroup(string groupId)
        {
            if (IsMandatoryChipGroup(groupId)) return true;
            if (AllowedChipGroups.Count == 0) return true;
            return ContainsIgnoreCase(AllowedChipGroups, groupId);
        }

        public int GetChipGroupOrder(string groupId)
        {
            if (AllowedChipGroups.Count > 0)
            {
                for (int i = 0; i < AllowedChipGroups.Count; i++)
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(AllowedChipGroups[i], groupId))
                        return i;
                }
            }
            if (IsMandatoryChipGroup(groupId))
                return AllowedChipGroups.Count + 100;
            return int.MaxValue;
        }

        public bool AllowsSectionCategory(string categoryId)
        {
            if (AllowedSectionCategories.Count == 0) return true;
            return ContainsIgnoreCase(AllowedSectionCategories, categoryId);
        }

        public bool AllowsGlossaryNamespace(string ns)
        {
            if (AllowedGlossaryNamespaces.Count == 0) return true;
            return ContainsIgnoreCase(AllowedGlossaryNamespaces, ns);
        }

        public bool AllowsGlossarySalience(GlossarySalience salience) =>
            IncludeBasicReferenceGlossary || salience != GlossarySalience.BasicReference;

        public static DescriptionPresentationPolicy CreateActionRoguelikeSummary(bool allowHandbookFormulaFallback = false) =>
            new DescriptionPresentationPolicy(
                policyId: "action-roguelike.summary",
                tier: DescriptionTier.Summary,
                chipDisplayMode: ChipDisplayModeIds.InlineText,
                allowedChipGroups: new[] { "scaling", "synergy", "build-tag", "risk" },
                mandatoryChipGroups: new[] { "risk" },
                maxChips: 3,
                matchedBuildTagsOnly: true,
                maxMatchedBuildTags: 1,
                numberDisplayMode: NumberDisplayModeIds.LiveOnly,
                missingValueFallback: allowHandbookFormulaFallback ? MissingValueFallbackIds.Formula : MissingValueFallbackIds.Dash,
                allowedSectionCategories: Array.Empty<string>(),
                maxSections: 0,
                maxRowsPerSection: 0,
                includeGlossary: false,
                allowedGlossaryNamespaces: new[] { "buff", "term", "series" },
                includeBasicReferenceGlossary: false,
                maxGlossaryEntries: 0,
                maxGlossaryDepth: 0,
                computeBreakdownDetails: false,
                computeBuildSources: false,
                computeDependencyAudit: false,
                showGlossaryTypeBadges: false,
                showDividerWhenNoDetails: false);

        /// <summary>
        /// Restrained pure Action-Roguelike detail tier: shows only filtered glossary &amp; key mechanic
        /// definitions (no attack-damage breakdown wall, no redundant Buff duration/stack rows).
        /// </summary>
        public static DescriptionPresentationPolicy CreateActionRoguelikeDetail(bool allowHandbookFormulaFallback = false) =>
            new DescriptionPresentationPolicy(
                policyId: "action-roguelike.detail",
                tier: DescriptionTier.Detail,
                chipDisplayMode: ChipDisplayModeIds.InlineText,
                allowedChipGroups: new[] { "scaling", "synergy", "build-tag", "risk" },
                mandatoryChipGroups: new[] { "risk" },
                maxChips: 3,
                matchedBuildTagsOnly: true,
                maxMatchedBuildTags: 1,
                numberDisplayMode: NumberDisplayModeIds.LiveOnly,
                missingValueFallback: allowHandbookFormulaFallback ? MissingValueFallbackIds.Formula : MissingValueFallbackIds.Dash,
                allowedSectionCategories: Array.Empty<string>(),
                maxSections: 0,
                maxRowsPerSection: 0,
                includeGlossary: true,
                allowedGlossaryNamespaces: new[] { "buff", "term", "series", "damage" },
                includeBasicReferenceGlossary: false, // Suppresses [Physical]/[Fire] textbook clutter; keeps KeyMechanic exceptions like [Ice]!
                maxGlossaryEntries: 6,
                maxGlossaryDepth: 2,
                computeBreakdownDetails: false,
                computeBuildSources: false,
                computeDependencyAudit: false,
                showGlossaryTypeBadges: false,
                showDividerWhenNoDetails: false);

        /// <summary>
        /// Optional Action-Roguelike detailed-numbers tier (e.g. player "Advanced Numbers" setting):
        /// keeps the same restrained InlineText header &amp; filtered glossary while adding concise
        /// live key attack numbers &amp; non-redundant Buff breakdown rows.
        /// </summary>
        public static DescriptionPresentationPolicy CreateActionRoguelikeDetailedNumbers(bool allowHandbookFormulaFallback = false) =>
            new DescriptionPresentationPolicy(
                policyId: "action-roguelike.detail-numbers",
                tier: DescriptionTier.Detail,
                chipDisplayMode: ChipDisplayModeIds.InlineText,
                allowedChipGroups: new[] { "scaling", "synergy", "build-tag", "risk" },
                mandatoryChipGroups: new[] { "risk" },
                maxChips: 3,
                matchedBuildTagsOnly: true,
                maxMatchedBuildTags: 1,
                numberDisplayMode: NumberDisplayModeIds.LiveOnly,
                missingValueFallback: allowHandbookFormulaFallback ? MissingValueFallbackIds.Formula : MissingValueFallbackIds.Dash,
                allowedSectionCategories: new[] { SectionCategoryIds.KeyDifference, SectionCategoryIds.BuffState },
                maxSections: 1,
                maxRowsPerSection: 3,
                includeGlossary: true,
                allowedGlossaryNamespaces: new[] { "buff", "term", "series", "damage" },
                includeBasicReferenceGlossary: false,
                maxGlossaryEntries: 6,
                maxGlossaryDepth: 2,
                computeBreakdownDetails: true,
                computeBuildSources: false,
                computeDependencyAudit: false,
                showGlossaryTypeBadges: false,
                showDividerWhenNoDetails: false);

        public static DescriptionPresentationPolicy CreateLootArpgFull() =>
            new DescriptionPresentationPolicy(
                policyId: "loot-arpg.full",
                tier: DescriptionTier.Detail,
                chipDisplayMode: ChipDisplayModeIds.FullPills,
                allowedChipGroups: new[] { "scaling", "damage", "synergy", "build-tag", "ability-meta", "risk" },
                mandatoryChipGroups: new[] { "risk" },
                maxChips: 8,
                matchedBuildTagsOnly: false,
                maxMatchedBuildTags: 4,
                numberDisplayMode: NumberDisplayModeIds.BaseAndLive,
                missingValueFallback: MissingValueFallbackIds.Formula,
                allowedSectionCategories: new[]
                {
                    SectionCategoryIds.ActionBreakdown,
                    SectionCategoryIds.FormulaBreakdown,
                    SectionCategoryIds.BuildSources,
                    SectionCategoryIds.BuffState
                },
                maxSections: 4,
                maxRowsPerSection: 8,
                includeGlossary: true,
                allowedGlossaryNamespaces: Array.Empty<string>(),
                includeBasicReferenceGlossary: true,
                maxGlossaryEntries: 8,
                maxGlossaryDepth: 3,
                computeBreakdownDetails: true,
                computeBuildSources: true,
                computeDependencyAudit: false,
                showGlossaryTypeBadges: true,
                showDividerWhenNoDetails: true);

        public static DescriptionPresentationPolicy CreateInspectorFull() =>
            new DescriptionPresentationPolicy(
                policyId: "inspector.full",
                tier: DescriptionTier.Inspector,
                chipDisplayMode: ChipDisplayModeIds.FullPills,
                allowedChipGroups: new[] { "scaling", "damage", "synergy", "build-tag", "ability-meta", "risk" },
                mandatoryChipGroups: new[] { "risk" },
                maxChips: 12,
                matchedBuildTagsOnly: false,
                maxMatchedBuildTags: 8,
                numberDisplayMode: NumberDisplayModeIds.Formula,
                missingValueFallback: MissingValueFallbackIds.Formula,
                allowedSectionCategories: Array.Empty<string>(),
                maxSections: 8,
                maxRowsPerSection: 12,
                includeGlossary: true,
                allowedGlossaryNamespaces: Array.Empty<string>(),
                includeBasicReferenceGlossary: true,
                maxGlossaryEntries: 14,
                maxGlossaryDepth: 3,
                computeBreakdownDetails: true,
                computeBuildSources: true,
                computeDependencyAudit: true,
                showGlossaryTypeBadges: true,
                showDividerWhenNoDetails: true);

        private static bool ContainsIgnoreCase(IReadOnlyList<string> list, string value)
        {
            if (list == null || list.Count == 0 || string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(list[i], value))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Pure, immutable view projection produced by applying a DescriptionPresentationPolicy to a
    /// canonical DescriptionDocument. Never touches Unity or gameplay objects; consumable by any
    /// binder (existing game Tooltip, uGUI Card, HUD, Wiki export, Inspector).
    /// </summary>
    public sealed class DescriptionViewProjection
    {
        public static readonly DescriptionViewProjection Empty = new DescriptionViewProjection(
            DescriptionPresentationPolicy.CreateActionRoguelikeSummary(),
            new DescriptionHeader(string.Empty),
            string.Empty,
            Array.Empty<DescriptionChip>(),
            Array.Empty<DescriptionChip>(),
            Array.Empty<InlineSpan>(),
            Array.Empty<DescriptionSection>(),
            Array.Empty<GlossaryEntry>(),
            DependencySet.Empty,
            canExpand: false);

        public DescriptionViewProjection(
            DescriptionPresentationPolicy policy,
            DescriptionHeader header,
            string inlineMetaLine,
            IReadOnlyList<DescriptionChip> chips,
            IReadOnlyList<DescriptionChip> mandatoryWarningChips,
            IReadOnlyList<InlineSpan> summary,
            IReadOnlyList<DescriptionSection> sections,
            IReadOnlyList<GlossaryEntry> glossary,
            DependencySet dependencies,
            bool canExpand)
        {
            Policy = policy ?? DescriptionPresentationPolicy.DefaultFull;
            Header = header;
            InlineMetaLine = inlineMetaLine ?? string.Empty;
            Chips = chips ?? Array.Empty<DescriptionChip>();
            MandatoryWarningChips = mandatoryWarningChips ?? Array.Empty<DescriptionChip>();
            Summary = summary ?? Array.Empty<InlineSpan>();
            Sections = sections ?? Array.Empty<DescriptionSection>();
            Glossary = glossary ?? Array.Empty<GlossaryEntry>();
            Dependencies = dependencies ?? DependencySet.Empty;
            CanExpand = canExpand;
        }

        public DescriptionPresentationPolicy Policy { get; }
        public DescriptionHeader Header { get; }
        public string InlineMetaLine { get; }
        public IReadOnlyList<DescriptionChip> Chips { get; }
        public IReadOnlyList<DescriptionChip> MandatoryWarningChips { get; }
        public IReadOnlyList<InlineSpan> Summary { get; }
        public IReadOnlyList<DescriptionSection> Sections { get; }
        public IReadOnlyList<GlossaryEntry> Glossary { get; }
        public DependencySet Dependencies { get; }
        public bool CanExpand { get; }
        public bool HasVisibleDetails => Sections.Count > 0 || Glossary.Count > 0;

        /// <summary>Projects a canonical DescriptionDocument through policy budgets, filters, and ordering.</summary>
        public static DescriptionViewProjection Apply(
            DescriptionDocument document,
            DescriptionPresentationPolicy policy,
            bool? canExpandOverride = null,
            string inlineMetaSeparator = " · ")
        {
            if (document == null) return Empty;
            policy = policy ?? DescriptionPresentationPolicy.DefaultFull;

            // 1. Filter, order, and cap chips while NEVER dropping mandatory safety/risk chips.
            var normalChips = new List<DescriptionChip>();
            var mandatoryChips = new List<DescriptionChip>();
            var seenChipKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int buildTagCount = 0;

            var sortedSource = new List<DescriptionChip>(document.Chips.Count);
            for (int i = 0; i < document.Chips.Count; i++)
            {
                var c = document.Chips[i];
                if (!string.IsNullOrWhiteSpace(c.Label))
                    sortedSource.Add(c);
            }
            sortedSource.Sort((a, b) =>
            {
                int ga = policy.GetChipGroupOrder(a.GroupId);
                int gb = policy.GetChipGroupOrder(b.GroupId);
                if (ga != gb) return ga.CompareTo(gb);
                if (a.Priority != b.Priority) return a.Priority.CompareTo(b.Priority);
                return StringComparer.Ordinal.Compare(a.Id, b.Id);
            });

            for (int i = 0; i < sortedSource.Count; i++)
            {
                var chip = sortedSource[i];
                string dedup = chip.GroupId + ":" + chip.Id;
                if (!seenChipKey.Add(dedup)) continue;

                if (policy.IsMandatoryChipGroup(chip.GroupId))
                {
                    mandatoryChips.Add(chip);
                    continue;
                }

                if (StringComparer.OrdinalIgnoreCase.Equals(policy.ChipDisplayMode, ChipDisplayModeIds.Hidden))
                    continue;
                if (!policy.AllowsChipGroup(chip.GroupId))
                    continue;

                if (StringComparer.OrdinalIgnoreCase.Equals(chip.GroupId, "build-tag"))
                {
                    if (policy.MatchedBuildTagsOnly && chip.State != ChipVisualState.Highlighted)
                        continue;
                    if (buildTagCount >= policy.MaxMatchedBuildTags)
                        continue;
                    buildTagCount++;
                }

                if (normalChips.Count < policy.MaxChips)
                    normalChips.Add(chip);
            }

            var finalChips = new List<DescriptionChip>(normalChips.Count + mandatoryChips.Count);
            finalChips.AddRange(normalChips);
            finalChips.AddRange(mandatoryChips);

            // Build clean low-noise inline metadata text (for InlineText mode) from non-mandatory chips.
            string inlineMeta = string.Empty;
            if (StringComparer.OrdinalIgnoreCase.Equals(policy.ChipDisplayMode, ChipDisplayModeIds.InlineText) &&
                normalChips.Count > 0)
            {
                var labels = new List<string>(normalChips.Count);
                for (int i = 0; i < normalChips.Count; i++)
                    labels.Add(normalChips[i].Label);
                inlineMeta = string.Join(inlineMetaSeparator ?? " · ", labels);
            }

            // 2. Filter sections by tier visibility, category allowlist, and budgets.
            var sections = new List<DescriptionSection>();
            bool allowExpandedSections = policy.Tier >= DescriptionTier.Detail;
            if (policy.MaxSections > 0)
            {
                var orderedSections = new List<DescriptionSection>(document.Sections);
                orderedSections.Sort((a, b) => a.Priority.CompareTo(b.Priority));

                for (int i = 0; i < orderedSections.Count && sections.Count < policy.MaxSections; i++)
                {
                    var sec = orderedSections[i];
                    if (sec == null || !sec.HasContent) continue;
                    if (!allowExpandedSections && sec.Visibility == SectionVisibility.Expanded) continue;
                    if (!policy.AllowsSectionCategory(sec.CategoryId)) continue;

                    if (policy.MaxRowsPerSection > 0 && sec.Rows.Count > policy.MaxRowsPerSection)
                    {
                        var trimmedRows = TrimRowsPreservingHighSeverity(sec.Rows, policy.MaxRowsPerSection);
                        sections.Add(new DescriptionSection(
                            sec.SectionId, sec.Visibility, sec.Title, sec.TitleRole, sec.Spans, trimmedRows, sec.Priority, sec.CategoryId));
                    }
                    else
                    {
                        sections.Add(sec);
                    }
                }
            }

            // 3. Filter glossary by policy toggle, namespace, salience, depth, and count budget.
            var glossary = new List<GlossaryEntry>();
            if (policy.IncludeGlossary && policy.MaxGlossaryEntries > 0)
            {
                var seenGlossary = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < document.Glossary.Count && glossary.Count < policy.MaxGlossaryEntries; i++)
                {
                    var entry = document.Glossary[i];
                    if (entry == null) continue;
                    if (!policy.AllowsGlossaryNamespace(entry.Reference.Namespace)) continue;
                    if (!policy.AllowsGlossarySalience(entry.Salience)) continue;
                    if (policy.MaxGlossaryDepth > 0 && entry.Depth > policy.MaxGlossaryDepth) continue;
                    if (seenGlossary.Add(entry.Reference.CanonicalKey))
                        glossary.Add(entry);
                }
            }

            bool canExpand = canExpandOverride ?? (document.CanExpand || document.HasDetails);
            return new DescriptionViewProjection(
                policy,
                document.Header,
                inlineMeta,
                finalChips,
                mandatoryChips,
                document.Summary,
                sections,
                glossary,
                document.Dependencies,
                canExpand);
        }

        private static int GetRowAlertSeverity(DescriptionRow row)
        {
            if (string.IsNullOrEmpty(row.ValueRole)) return 0;
            if (StringComparer.OrdinalIgnoreCase.Equals(row.ValueRole, "value.error")) return 2;
            if (StringComparer.OrdinalIgnoreCase.Equals(row.ValueRole, "value.missing")) return 1;
            return 0;
        }

        private static List<DescriptionRow> TrimRowsPreservingHighSeverity(IReadOnlyList<DescriptionRow> rows, int maxRows)
        {
            bool hasOverflowAlert = false;
            for (int r = maxRows; r < rows.Count; r++)
            {
                if (GetRowAlertSeverity(rows[r]) > 0)
                {
                    hasOverflowAlert = true;
                    break;
                }
            }

            if (!hasOverflowAlert)
            {
                var direct = new List<DescriptionRow>(maxRows);
                for (int r = 0; r < maxRows; r++)
                    direct.Add(rows[r]);
                return direct;
            }

            var keptIndices = new List<int>(maxRows);
            for (int sev = 2; sev >= 0 && keptIndices.Count < maxRows; sev--)
            {
                for (int r = 0; r < rows.Count && keptIndices.Count < maxRows; r++)
                {
                    if (GetRowAlertSeverity(rows[r]) == sev)
                        keptIndices.Add(r);
                }
            }

            keptIndices.Sort();
            var trimmed = new List<DescriptionRow>(keptIndices.Count);
            for (int i = 0; i < keptIndices.Count; i++)
                trimmed.Add(rows[keptIndices[i]]);
            return trimmed;
        }
    }
}
