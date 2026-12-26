using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ZeroEngine.Director
{
    public enum BuildAdviceEvidenceLevel
    {
        DirectlyProvable = 0,
        ConditionallyProvable = 1,
        MechanicSynergy = 2,
        ExperimentalTrendOnly = 3,
        UncoveredOrConflicted = 4
    }

    public enum BuildAdviceKind
    {
        SynergyThresholdCross = 0,
        AbilityInstallBlocked = 1,
        StatSaturationWarning = 2,
        StatMarginalGain = 3,
        MechanicCombo = 4,
        FallbackOriginalCopy = 5
    }

    public enum BuildStatModKind
    {
        Flat = 0,
        PercentAdd = 1,
        PercentMult = 2,
        Unknown = 3
    }

    public sealed class BuildStatModifierSpec
    {
        public string StatId { get; set; } = string.Empty;
        public BuildStatModKind ModKind { get; set; } = BuildStatModKind.Flat;
        public double Value { get; set; }
        public int Order { get; set; }
        public bool IsDynamicFormula { get; set; }
        public string ScopeLabel { get; set; } = string.Empty;
    }

    public sealed class BuildStatSnapshot
    {
        public string StatId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public double BaseValue { get; set; }
        public List<BuildStatModifierSpec> ExistingModifiers { get; set; } = new();
        public double? SoftCap { get; set; }
        public double? HardCap { get; set; }
        public bool AllowNegative { get; set; }
        public bool Rounded { get; set; }
        public double? PrecomputedBeforeValue { get; set; }
        public double? PrecomputedAfterUncappedValue { get; set; }
        public double? PrecomputedAfterValue { get; set; }
        public string SecondaryScopeLabel { get; set; } = string.Empty;
        public double? SecondaryCurrentValue { get; set; }
        public double? SecondaryHardCap { get; set; }
        public bool HasOverflowConversion { get; set; }
    }

    public sealed class BuildSynergyThresholdSpec
    {
        public string SeriesId { get; set; } = string.Empty;
        public string SeriesDisplayName { get; set; } = string.Empty;
        public double ThresholdValue { get; set; }
        public string TierLabel { get; set; } = string.Empty;
        public string RewardSummary { get; set; } = string.Empty;
        public bool IsBlockedByPassive { get; set; }
        public string BlockerSourceLabel { get; set; } = string.Empty;
    }

    public sealed class BuildComboRuleSpec
    {
        public string ComboId { get; set; } = string.Empty;
        public string CandidateId { get; set; } = string.Empty;
        public List<string> RequiredOwnedIds { get; set; } = new();
        public string TargetScope { get; set; } = string.Empty;
        public string Headline { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
    }

    public sealed class BuildOfferCandidateSpec
    {
        public string CandidateId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string MainSeriesId { get; set; } = string.Empty;
        public List<string> ExtraSeriesIds { get; set; } = new();
        public double SynergyContribution { get; set; }
        public bool IsCardAbilityBlocked { get; set; }
        public string CardAbilityBlockerSource { get; set; } = string.Empty;
        public List<BuildStatModifierSpec> StaticModifiers { get; set; } = new();
        public bool HasDynamicAbilityOnly { get; set; }
        public bool HasUnsupportedModOrConflict { get; set; }
    }

    public sealed class BuildSnapshotSpec
    {
        public HashSet<string> OwnedCandidateIds { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> SeriesProgress { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, BuildStatSnapshot> StatsById { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<BuildSynergyThresholdSpec>> SynergyThresholdsBySeries { get; set; } = new(StringComparer.Ordinal);
        public List<BuildComboRuleSpec> ComboRules { get; set; } = new();
    }

    public sealed class BuildAdviceEntry
    {
        public BuildAdviceKind Kind { get; set; }
        public BuildAdviceEvidenceLevel EvidenceLevel { get; set; }
        public string Headline { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public string Scope { get; set; } = string.Empty;
        public string Blocker { get; set; } = string.Empty;
        public string SeriesOrStatId { get; set; } = string.Empty;
        public double BeforeValue { get; set; }
        public double AfterValue { get; set; }
        public double NetRelativeGainPct { get; set; }
    }

    public sealed class BuildOfferAdviceReport
    {
        public string CandidateId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public BuildAdviceEntry PrimaryEntry { get; set; }
        public List<BuildAdviceEntry> Entries { get; } = new();
        public int CrossedThresholdCount { get; set; }
        public int BlockedThresholdCount { get; set; }
        public bool HasCardAbilityBlocker { get; set; }
        public bool HasSaturationWarning { get; set; }
        public bool HasMechanicCombo { get; set; }
        public bool UsedFallbackCopyOnly { get; set; }
    }

    public sealed class BuildCatalogAdviceSummary
    {
        public int TotalCandidates { get; set; }
        public int CandidatesCrossingAtLeastOneThreshold { get; set; }
        public int CandidatesCrossingMultipleThresholds { get; set; }
        public int CandidatesWithBlockedThresholds { get; set; }
        public int CandidatesWithCardAbilityBlocked { get; set; }
        public int CandidatesWithStatMarginalInfo { get; set; }
        public int CandidatesWithSaturationWarning { get; set; }
        public int CandidatesWithMechanicCombo { get; set; }
        public int CandidatesWithFallbackOnly { get; set; }
        public List<BuildOfferAdviceReport> Reports { get; } = new();
    }

    /// <summary>
    /// Strict read-only offer/build relative-value evaluator.
    /// Never consumes RNG, never mutates candidate weights, rarity, order, price, or runtime state.
    /// </summary>
    public static class BuildAdviceEvaluator
    {
        private const double Epsilon = 1e-6;

        public static BuildOfferAdviceReport EvaluateCandidate(
            BuildSnapshotSpec snapshot,
            BuildOfferCandidateSpec candidate)
        {
            if (candidate == null)
                throw new ArgumentNullException(nameof(candidate));

            var report = new BuildOfferAdviceReport
            {
                CandidateId = candidate.CandidateId ?? string.Empty,
                DisplayName = string.IsNullOrWhiteSpace(candidate.DisplayName) ? (candidate.CandidateId ?? string.Empty) : candidate.DisplayName
            };

            if (snapshot == null || candidate.HasUnsupportedModOrConflict)
            {
                AddFallback(report, "Unsupported mod, dynamic conflict, or missing snapshot; retain original copy.");
                return report;
            }

            // 1. Direct card ability install blocker (e.g., class passive blocking card abilities).
            if (candidate.IsCardAbilityBlocked)
            {
                report.HasCardAbilityBlocker = true;
                string blocker = string.IsNullOrWhiteSpace(candidate.CardAbilityBlockerSource)
                    ? "Passive rule"
                    : candidate.CardAbilityBlockerSource;
                report.Entries.Add(new BuildAdviceEntry
                {
                    Kind = BuildAdviceKind.AbilityInstallBlocked,
                    EvidenceLevel = BuildAdviceEvidenceLevel.DirectlyProvable,
                    Headline = $"效果被拦截（{blocker}）",
                    Detail = $"该项技能效果将被 {blocker} 拦截，仅保留允许的羁绊/基础属性变化。",
                    Scope = "card.ability",
                    Blocker = blocker,
                    SeriesOrStatId = candidate.CandidateId ?? string.Empty
                });
            }

            // 2. Synergy threshold crossings (main + deduplicated extra series).
            EvaluateSynergyCrossings(snapshot, candidate, report);

            // 3. Read-only ordered static stat projection & cap/saturation warnings.
            EvaluateStaticModifiers(snapshot, candidate, report);

            // 4. Deterministic mechanic combos (strictly against already-owned items, never sibling offers).
            EvaluateCombos(snapshot, candidate, report);

            if (report.Entries.Count == 0)
            {
                AddFallback(report, candidate.HasDynamicAbilityOnly
                    ? "Dynamic ability-only candidate without provable static crossing; keep original card copy."
                    : "No provable threshold, stat margin, or combo delta; keep original copy.");
                return report;
            }

            report.PrimaryEntry = SelectPrimaryEntry(report.Entries);
            return report;
        }

        public static BuildCatalogAdviceSummary EvaluateCatalog(
            BuildSnapshotSpec snapshot,
            IReadOnlyList<BuildOfferCandidateSpec> candidates)
        {
            var summary = new BuildCatalogAdviceSummary();
            if (candidates == null)
                return summary;

            summary.TotalCandidates = candidates.Count;
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c == null) continue;
                var rep = EvaluateCandidate(snapshot, c);
                summary.Reports.Add(rep);

                if (rep.CrossedThresholdCount >= 1) summary.CandidatesCrossingAtLeastOneThreshold++;
                if (rep.CrossedThresholdCount >= 2) summary.CandidatesCrossingMultipleThresholds++;
                if (rep.BlockedThresholdCount > 0) summary.CandidatesWithBlockedThresholds++;
                if (rep.HasCardAbilityBlocker) summary.CandidatesWithCardAbilityBlocked++;
                if (rep.HasSaturationWarning) summary.CandidatesWithSaturationWarning++;
                if (rep.HasMechanicCombo) summary.CandidatesWithMechanicCombo++;
                if (rep.Entries.Any(e => e.Kind == BuildAdviceKind.StatMarginalGain)) summary.CandidatesWithStatMarginalInfo++;
                if (rep.UsedFallbackCopyOnly) summary.CandidatesWithFallbackOnly++;
            }

            return summary;
        }

        /// <summary>
        /// Evaluates ordered stat modifiers (Flat, PercentAdd, PercentMult) sorted by ascending Order,
        /// matching StatModifierArithmetic.EvaluateOrdered (adjacent PercentAdd grouped, empty list preserves
        /// baseValue unclamped, optional negative clamp).
        /// </summary>
        public static double EvaluateOrderedStat(
            double baseValue,
            IReadOnlyList<BuildStatModifierSpec> modifiers,
            bool allowNegative = false,
            double? hardCap = null) =>
            EvaluateOrderedStat(baseValue, modifiers, allowNegative, hardCap, rounded: false);

        /// <summary>
        /// Evaluates ordered stat modifiers (Flat, PercentAdd, PercentMult) sorted by ascending Order
        /// with explicit ceiling rounding support.
        /// </summary>
        public static double EvaluateOrderedStat(
            double baseValue,
            IReadOnlyList<BuildStatModifierSpec> modifiers,
            bool allowNegative,
            double? hardCap,
            bool rounded)
        {
            if (modifiers == null || modifiers.Count == 0)
            {
                return hardCap.HasValue && baseValue > hardCap.Value ? hardCap.Value : baseValue;
            }

            var ordered = new List<BuildStatModifierSpec>(modifiers.Count);
            for (int i = 0; i < modifiers.Count; i++)
            {
                var m = modifiers[i];
                if (m != null && !m.IsDynamicFormula
                    && (m.ModKind == BuildStatModKind.Flat
                        || m.ModKind == BuildStatModKind.PercentAdd
                        || m.ModKind == BuildStatModKind.PercentMult))
                {
                    ordered.Add(m);
                }
            }
            if (ordered.Count == 0)
            {
                return hardCap.HasValue && baseValue > hardCap.Value ? hardCap.Value : baseValue;
            }

            ordered.Sort((a, b) => a.Order.CompareTo(b.Order));

            double value = baseValue;
            double percentAddSum = 0d;
            for (int i = 0; i < ordered.Count; i++)
            {
                var m = ordered[i];
                if (m.ModKind == BuildStatModKind.Flat)
                {
                    value += m.Value;
                }
                else if (m.ModKind == BuildStatModKind.PercentAdd)
                {
                    percentAddSum += m.Value;
                    bool nextIsAdditive = i + 1 < ordered.Count
                                          && ordered[i + 1].ModKind == BuildStatModKind.PercentAdd;
                    if (!nextIsAdditive)
                    {
                        value *= 1.0 + percentAddSum;
                        percentAddSum = 0d;
                    }
                }
                else if (m.ModKind == BuildStatModKind.PercentMult)
                {
                    value *= 1.0 + m.Value;
                }
            }

            if (rounded)
                value = Math.Ceiling(value);
            if (!allowNegative && value < 0d)
                value = 0d;
            if (value > int.MaxValue)
                value = int.MaxValue;
            if (hardCap.HasValue && value > hardCap.Value)
                value = hardCap.Value;
            return value;
        }

        private static void EvaluateSynergyCrossings(
            BuildSnapshotSpec snapshot,
            BuildOfferCandidateSpec candidate,
            BuildOfferAdviceReport report)
        {
            if (candidate.SynergyContribution <= Epsilon || snapshot.SynergyThresholdsBySeries == null)
                return;

            var uniqueSeries = new List<string>();
            if (!string.IsNullOrWhiteSpace(candidate.MainSeriesId))
                uniqueSeries.Add(candidate.MainSeriesId);
            if (candidate.ExtraSeriesIds != null)
            {
                for (int i = 0; i < candidate.ExtraSeriesIds.Count; i++)
                {
                    string extra = candidate.ExtraSeriesIds[i];
                    if (!string.IsNullOrWhiteSpace(extra) && !uniqueSeries.Contains(extra, StringComparer.Ordinal))
                        uniqueSeries.Add(extra);
                }
            }

            for (int s = 0; s < uniqueSeries.Count; s++)
            {
                string seriesId = uniqueSeries[s];
                if (!snapshot.SynergyThresholdsBySeries.TryGetValue(seriesId, out var thresholds) || thresholds == null || thresholds.Count == 0)
                    continue;

                double current = snapshot.SeriesProgress != null && snapshot.SeriesProgress.TryGetValue(seriesId, out double cur) ? cur : 0d;
                double projected = current + candidate.SynergyContribution;

                var sorted = thresholds.Where(t => t != null).OrderBy(t => t.ThresholdValue).ToList();
                for (int t = 0; t < sorted.Count; t++)
                {
                    var tier = sorted[t];
                    if (current + Epsilon < tier.ThresholdValue && tier.ThresholdValue <= projected + Epsilon)
                    {
                        report.CrossedThresholdCount++;
                        string seriesName = string.IsNullOrWhiteSpace(tier.SeriesDisplayName) ? seriesId : tier.SeriesDisplayName;
                        string curTxt = current.ToString("0.##", CultureInfo.InvariantCulture);
                        string projTxt = projected.ToString("0.##", CultureInfo.InvariantCulture);
                        string tierDesc = string.IsNullOrWhiteSpace(tier.RewardSummary)
                            ? (string.IsNullOrWhiteSpace(tier.TierLabel) ? $"阈值 {tier.ThresholdValue:0.##}" : tier.TierLabel)
                            : tier.RewardSummary;

                        if (tier.IsBlockedByPassive)
                        {
                            report.BlockedThresholdCount++;
                            string blocker = string.IsNullOrWhiteSpace(tier.BlockerSourceLabel) ? "职业被动" : tier.BlockerSourceLabel;
                            report.Entries.Add(new BuildAdviceEntry
                            {
                                Kind = BuildAdviceKind.SynergyThresholdCross,
                                EvidenceLevel = BuildAdviceEvidenceLevel.DirectlyProvable,
                                Headline = $"{seriesName} {curTxt}→{projTxt}（达档但被 {blocker} 拦截）",
                                Detail = $"跨过 {tier.ThresholdValue:0.##} 档（{tierDesc}），但当前 {blocker} 会阻止该羁绊能力安装。",
                                Scope = "synergy:" + seriesId,
                                Blocker = blocker,
                                SeriesOrStatId = seriesId,
                                BeforeValue = current,
                                AfterValue = projected
                            });
                        }
                        else
                        {
                            report.Entries.Add(new BuildAdviceEntry
                            {
                                Kind = BuildAdviceKind.SynergyThresholdCross,
                                EvidenceLevel = BuildAdviceEvidenceLevel.DirectlyProvable,
                                Headline = $"{seriesName} {curTxt}→{projTxt}，激活 {tierDesc}",
                                Detail = $"跨过 {tier.ThresholdValue:0.##} 阈值档（{tierDesc}）。",
                                Scope = "synergy:" + seriesId,
                                SeriesOrStatId = seriesId,
                                BeforeValue = current,
                                AfterValue = projected
                            });
                        }
                    }
                }
            }
        }

        private static void EvaluateStaticModifiers(
            BuildSnapshotSpec snapshot,
            BuildOfferCandidateSpec candidate,
            BuildOfferAdviceReport report)
        {
            if (candidate.StaticModifiers == null || candidate.StaticModifiers.Count == 0 || snapshot.StatsById == null)
                return;

            var byStat = new Dictionary<string, List<BuildStatModifierSpec>>(StringComparer.Ordinal);
            var incompleteStats = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < candidate.StaticModifiers.Count; i++)
            {
                var mod = candidate.StaticModifiers[i];
                if (mod == null || string.IsNullOrWhiteSpace(mod.StatId))
                    continue;
                if (mod.IsDynamicFormula || mod.ModKind == BuildStatModKind.Unknown)
                {
                    // Dynamic formula or unknown modifier type on this stat prevents provable static net gain.
                    incompleteStats.Add(mod.StatId);
                    continue;
                }
                if (!byStat.TryGetValue(mod.StatId, out var list))
                {
                    list = new List<BuildStatModifierSpec>();
                    byStat[mod.StatId] = list;
                }
                list.Add(mod);
            }

            foreach (var pair in byStat.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (incompleteStats.Contains(pair.Key))
                    continue;
                if (!snapshot.StatsById.TryGetValue(pair.Key, out var statSnap) || statSnap == null)
                    continue;

                var existing = statSnap.ExistingModifiers ?? new List<BuildStatModifierSpec>();
                bool existingIncomplete = false;
                for (int i = 0; i < existing.Count; i++)
                {
                    var em = existing[i];
                    if (em != null && (em.IsDynamicFormula
                        || (em.ModKind != BuildStatModKind.Flat
                            && em.ModKind != BuildStatModKind.PercentAdd
                            && em.ModKind != BuildStatModKind.PercentMult)))
                    {
                        existingIncomplete = true;
                        break;
                    }
                }
                bool hasCompletePrecomputed = statSnap.PrecomputedBeforeValue.HasValue
                    && statSnap.PrecomputedAfterValue.HasValue
                    && !double.IsNaN(statSnap.PrecomputedBeforeValue.Value)
                    && !double.IsInfinity(statSnap.PrecomputedBeforeValue.Value)
                    && !double.IsNaN(statSnap.PrecomputedAfterValue.Value)
                    && !double.IsInfinity(statSnap.PrecomputedAfterValue.Value)
                    && (!statSnap.PrecomputedAfterUncappedValue.HasValue
                        || (!double.IsNaN(statSnap.PrecomputedAfterUncappedValue.Value)
                            && !double.IsInfinity(statSnap.PrecomputedAfterUncappedValue.Value)));

                // F17: Existing dynamic/unknown modifiers require a COMPLETE finite precomputed pair;
                // never fall back to evaluating with dropped dynamic modifiers.
                if (existingIncomplete && !hasCompletePrecomputed)
                    continue;

                double? effectiveCap = statSnap.HasOverflowConversion ? null : statSnap.HardCap;
                double beforeUncapped;
                double before;
                double afterUncapped;
                double after;
                if (hasCompletePrecomputed)
                {
                    beforeUncapped = statSnap.PrecomputedBeforeValue.Value;
                    before = effectiveCap.HasValue && beforeUncapped > effectiveCap.Value ? effectiveCap.Value : beforeUncapped;
                    afterUncapped = statSnap.PrecomputedAfterUncappedValue ?? statSnap.PrecomputedAfterValue.Value;
                    after = effectiveCap.HasValue && afterUncapped > effectiveCap.Value ? effectiveCap.Value : statSnap.PrecomputedAfterValue.Value;
                }
                else
                {
                    var combined = new List<BuildStatModifierSpec>(existing.Count + pair.Value.Count);
                    combined.AddRange(existing);
                    combined.AddRange(pair.Value);

                    beforeUncapped = EvaluateOrderedStat(statSnap.BaseValue, existing, statSnap.AllowNegative, null, statSnap.Rounded);
                    before = effectiveCap.HasValue && beforeUncapped > effectiveCap.Value ? effectiveCap.Value : beforeUncapped;
                    afterUncapped = EvaluateOrderedStat(statSnap.BaseValue, combined, statSnap.AllowNegative, null, statSnap.Rounded);
                    after = effectiveCap.HasValue && afterUncapped > effectiveCap.Value ? effectiveCap.Value : afterUncapped;
                }

                double netDelta = after - before;
                double relGainPct = Math.Abs(before) > Epsilon ? (netDelta / Math.Abs(before)) * 100.0 : 0d;
                string statName = string.IsNullOrWhiteSpace(statSnap.DisplayName) ? statSnap.StatId : statSnap.DisplayName;

                // Secondary scope hard-cap saturation (e.g. FlyingBlade crit already 100%, base attack still gains).
                if (!string.IsNullOrWhiteSpace(statSnap.SecondaryScopeLabel)
                    && statSnap.SecondaryCurrentValue.HasValue
                    && statSnap.SecondaryHardCap.HasValue
                    && statSnap.SecondaryCurrentValue.Value >= statSnap.SecondaryHardCap.Value - Epsilon
                    && !statSnap.HasOverflowConversion)
                {
                    report.HasSaturationWarning = true;
                    string baseNote;
                    if (netDelta > Epsilon)
                        baseNote = $"其余攻击仍可提升（{before:0.##}→{after:0.##}）";
                    else if (netDelta < -Epsilon)
                        baseNote = $"且主体该属性将降低（{before:0.##}→{after:0.##}）";
                    else if (statSnap.HardCap.HasValue && after >= statSnap.HardCap.Value - Epsilon)
                        baseNote = "且主体该属性也已达上限";
                    else
                        baseNote = "且主体该属性无净变化";

                    report.Entries.Add(new BuildAdviceEntry
                    {
                        Kind = BuildAdviceKind.StatSaturationWarning,
                        EvidenceLevel = BuildAdviceEvidenceLevel.ConditionallyProvable,
                        Headline = $"{statSnap.SecondaryScopeLabel}{statName}已满，{baseNote}",
                        Detail = $"子域 {statSnap.SecondaryScopeLabel} 当前 {statSnap.SecondaryCurrentValue.Value:0.##} 已达上限 {statSnap.SecondaryHardCap.Value:0.##} 且无溢出转化。",
                        Scope = statSnap.SecondaryScopeLabel,
                        SeriesOrStatId = statSnap.StatId,
                        BeforeValue = before,
                        AfterValue = after,
                        NetRelativeGainPct = relGainPct
                    });
                    continue;
                }

                // Primary hard-cap saturation check: report only newly wasted overflow, not pre-existing excess.
                if (statSnap.HardCap.HasValue && afterUncapped > statSnap.HardCap.Value + Epsilon && !statSnap.HasOverflowConversion)
                {
                    double preExistingOverflow = Math.Max(0d, beforeUncapped - statSnap.HardCap.Value);
                    double totalOverflow = Math.Max(0d, afterUncapped - statSnap.HardCap.Value);
                    double newWasted = Math.Max(0d, totalOverflow - preExistingOverflow);
                    if (newWasted > Epsilon || netDelta > Epsilon)
                    {
                        report.HasSaturationWarning = true;
                        report.Entries.Add(new BuildAdviceEntry
                        {
                            Kind = BuildAdviceKind.StatSaturationWarning,
                            EvidenceLevel = BuildAdviceEvidenceLevel.ConditionallyProvable,
                            Headline = $"{statName} 接近/触发上限（{before:0.##}→{after:0.##}，新增溢出 {newWasted:0.##}）",
                            Detail = $"无溢出转化机制，本次新增超出上限 {statSnap.HardCap.Value:0.##} 的 {newWasted:0.##} 不会生效。",
                            Scope = "stat:" + statSnap.StatId,
                            SeriesOrStatId = statSnap.StatId,
                            BeforeValue = before,
                            AfterValue = after,
                            NetRelativeGainPct = relGainPct
                        });
                        continue;
                    }
                }

                if (Math.Abs(netDelta) > Epsilon)
                {
                    string relSuffix = Math.Abs(before) > Epsilon
                        ? $"（净增 {relGainPct:+0.##;-0.##;0}%）"
                        : string.Empty;
                    report.Entries.Add(new BuildAdviceEntry
                    {
                        Kind = BuildAdviceKind.StatMarginalGain,
                        EvidenceLevel = BuildAdviceEvidenceLevel.DirectlyProvable,
                        Headline = $"{statName} {before:0.##}→{after:0.##}{relSuffix}",
                        Detail = $"基于当前有序属性栈只读推算，不改变抽选权重。",
                        Scope = "stat:" + statSnap.StatId,
                        SeriesOrStatId = statSnap.StatId,
                        BeforeValue = before,
                        AfterValue = after,
                        NetRelativeGainPct = relGainPct
                    });
                }
            }
        }

        private static void EvaluateCombos(
            BuildSnapshotSpec snapshot,
            BuildOfferCandidateSpec candidate,
            BuildOfferAdviceReport report)
        {
            if (snapshot.ComboRules == null || snapshot.ComboRules.Count == 0 || snapshot.OwnedCandidateIds == null)
                return;

            for (int i = 0; i < snapshot.ComboRules.Count; i++)
            {
                var rule = snapshot.ComboRules[i];
                if (rule == null || !string.Equals(rule.CandidateId, candidate.CandidateId, StringComparison.Ordinal))
                    continue;
                if (rule.RequiredOwnedIds == null || rule.RequiredOwnedIds.Count == 0)
                    continue;

                bool allOwned = true;
                for (int r = 0; r < rule.RequiredOwnedIds.Count; r++)
                {
                    if (!snapshot.OwnedCandidateIds.Contains(rule.RequiredOwnedIds[r]))
                    {
                        allOwned = false;
                        break;
                    }
                }

                if (!allOwned)
                    continue;

                report.HasMechanicCombo = true;
                report.Entries.Add(new BuildAdviceEntry
                {
                    Kind = BuildAdviceKind.MechanicCombo,
                    EvidenceLevel = BuildAdviceEvidenceLevel.MechanicSynergy,
                    Headline = rule.Headline,
                    Detail = rule.Detail,
                    Scope = string.IsNullOrWhiteSpace(rule.TargetScope) ? "combo" : rule.TargetScope,
                    SeriesOrStatId = rule.ComboId
                });
            }
        }

        private static void AddFallback(BuildOfferAdviceReport report, string detail)
        {
            report.UsedFallbackCopyOnly = true;
            var entry = new BuildAdviceEntry
            {
                Kind = BuildAdviceKind.FallbackOriginalCopy,
                EvidenceLevel = BuildAdviceEvidenceLevel.UncoveredOrConflicted,
                Headline = string.Empty,
                Detail = detail,
                Scope = "fallback"
            };
            report.Entries.Add(entry);
            report.PrimaryEntry = entry;
        }

        private static BuildAdviceEntry SelectPrimaryEntry(List<BuildAdviceEntry> entries)
        {
            BuildAdviceEntry best = entries[0];
            int bestRank = GetEntryRank(best);
            for (int i = 1; i < entries.Count; i++)
            {
                int rank = GetEntryRank(entries[i]);
                if (rank < bestRank)
                {
                    best = entries[i];
                    bestRank = rank;
                }
            }

            // If a card ability is blocked by a passive AND another unblocked synergy still crosses,
            // keep the blocker warning primary while surfacing the still-active partial effect in one line.
            if (best.Kind == BuildAdviceKind.AbilityInstallBlocked)
            {
                BuildAdviceEntry activeSynergy = null;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Kind == BuildAdviceKind.SynergyThresholdCross && string.IsNullOrEmpty(entries[i].Blocker))
                    {
                        activeSynergy = entries[i];
                        break;
                    }
                }
                if (activeSynergy != null)
                {
                    return new BuildAdviceEntry
                    {
                        Kind = best.Kind,
                        EvidenceLevel = best.EvidenceLevel,
                        Headline = $"{best.Headline}；仍激活 {activeSynergy.Headline}",
                        Detail = $"{best.Detail} {activeSynergy.Detail}",
                        Scope = best.Scope,
                        Blocker = best.Blocker,
                        SeriesOrStatId = best.SeriesOrStatId
                    };
                }
            }

            return best;
        }

        private static int GetEntryRank(BuildAdviceEntry entry)
        {
            if (entry.Kind == BuildAdviceKind.AbilityInstallBlocked) return 0;
            if (entry.Kind == BuildAdviceKind.SynergyThresholdCross && !string.IsNullOrEmpty(entry.Blocker)) return 1;
            if (entry.Kind == BuildAdviceKind.StatSaturationWarning) return 2;
            if (entry.Kind == BuildAdviceKind.SynergyThresholdCross) return 3;
            if (entry.Kind == BuildAdviceKind.MechanicCombo) return 4;
            if (entry.Kind == BuildAdviceKind.StatMarginalGain) return 5;
            return 9;
        }
    }
}
