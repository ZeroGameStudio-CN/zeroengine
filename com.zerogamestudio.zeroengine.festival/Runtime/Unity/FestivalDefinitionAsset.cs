using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Festival.Unity
{
    /// <summary>
    /// Serializable calendar rule entry stored inside <see cref="FestivalDefinitionAsset"/>.
    /// </summary>
    [Serializable]
    public sealed class FestivalDateRuleConfig
    {
        public FestivalDateRuleKind kind = FestivalDateRuleKind.FixedGregorian;

        [Header("Fixed Gregorian (inclusive; supports year wrap e.g. 12/28..1/3)")]
        [Range(1, 12)] public int startMonth = 12;
        [Range(1, 31)] public int startDay = 20;
        [Range(1, 12)] public int endMonth = 12;
        [Range(1, 31)] public int endDay = 26;
        [Tooltip("Optional peak month (0 = no peak day).")]
        [Range(0, 12)] public int peakMonth = 12;
        [Range(0, 31)] public int peakDay = 25;

        [Header("Chinese Lunar (built-in 2020..2060 table)")]
        [Range(1, 12)] public int lunarMonth = 1;
        [Range(1, 30)] public int lunarDay = 1;
        public bool includeLeapMonth;

        [Header("Nth Weekday of Month")]
        [Range(1, 12)] public int weekdayMonth = 11;
        public DayOfWeek dayOfWeek = DayOfWeek.Thursday;
        [Tooltip("1..5 for Nth weekday from start, or -1 for last weekday of month.")]
        public int weekdayOccurrence = 4;

        [Header("Window Expansion (Lunar / Nth Weekday)")]
        [Min(0)] public int daysBefore = 5;
        [Min(0)] public int daysAfter = 7;

        public IFestivalDateRule ToRule()
        {
            switch (kind)
            {
                case FestivalDateRuleKind.ChineseLunar:
                    return new ChineseLunarRule(lunarMonth, lunarDay, daysBefore, daysAfter, includeLeapMonth);

                case FestivalDateRuleKind.NthWeekdayOfMonth:
                    return new NthWeekdayRule(weekdayMonth, dayOfWeek, weekdayOccurrence, daysBefore, daysAfter);

                case FestivalDateRuleKind.FixedGregorian:
                default:
                    return new FixedGregorianRule(startMonth, startDay, endMonth, endDay, peakMonth, peakDay);
            }
        }
    }

    /// <summary>
    /// Authorable ScriptableObject defining a festival's identity, calendar rules, priority,
    /// and game-specific typed extensions (lighting, BGM, dialogue tags, etc.).
    /// </summary>
    [CreateAssetMenu(fileName = "FestivalDefinition", menuName = "ZeroEngine/Festival/Festival Definition")]
    public sealed class FestivalDefinitionAsset : ScriptableObject
    {
        [Tooltip("Stable lowercase identifier, e.g. christmas, spring_festival, mid_autumn.")]
        [SerializeField] private string festivalId = "christmas";
        [SerializeField] private string displayName = "圣诞节";
        [Tooltip("Higher priority wins PrimaryFestival when multiple festivals overlap.")]
        [SerializeField] private int priority = 100;
        [Tooltip("When true, this festival prevents other exclusive festivals from co-activating while it is primary.")]
        [SerializeField] private bool exclusivePrimary = true;
        [Tooltip("When true, this festival only activates automatically after a Verified server/platform clock reading (immune to offline OS date edits). Still previewable via Editor/Debug override.")]
        [SerializeField] private bool requireVerifiedClock;
        [SerializeField] private List<FestivalDateRuleConfig> rules = new List<FestivalDateRuleConfig>();
        [Tooltip("Optional game-specific ScriptableObject extensions (e.g. room vision, rim profile, BGM theme).")]
        [SerializeField] private List<ScriptableObject> extensions = new List<ScriptableObject>();

        public string FestivalId => string.IsNullOrWhiteSpace(festivalId) ? name : festivalId.Trim();
        public string DisplayName => string.IsNullOrWhiteSpace(displayName) ? FestivalId : displayName.Trim();
        public int Priority => priority;
        public bool ExclusivePrimary => exclusivePrimary;
        public bool RequireVerifiedClock => requireVerifiedClock;
        public IReadOnlyList<FestivalDateRuleConfig> Rules => rules;
        public IReadOnlyList<ScriptableObject> Extensions => extensions;

        public FestivalRuleDefinition ToRuleDefinition()
        {
            var resolved = new List<IFestivalDateRule>(rules != null ? rules.Count : 0);
            if (rules != null)
            {
                for (int i = 0; i < rules.Count; i++)
                {
                    if (rules[i] != null)
                        resolved.Add(rules[i].ToRule());
                }
            }

            return new FestivalRuleDefinition(FestivalId, DisplayName, priority, exclusivePrimary, resolved, requireVerifiedClock);
        }

        public bool TryGetExtension<T>(out T extension) where T : ScriptableObject
        {
            extension = null;
            if (extensions == null)
                return false;

            for (int i = 0; i < extensions.Count; i++)
            {
                if (extensions[i] is T typed)
                {
                    extension = typed;
                    return true;
                }
            }

            return false;
        }

        public void ConfigureForScript(
            string id,
            string title,
            int festivalPriority,
            bool exclusive,
            IEnumerable<FestivalDateRuleConfig> ruleConfigs,
            IEnumerable<ScriptableObject> extensionAssets = null)
        {
            festivalId = id ?? string.Empty;
            displayName = title ?? string.Empty;
            priority = festivalPriority;
            exclusivePrimary = exclusive;
            rules = ruleConfigs != null ? new List<FestivalDateRuleConfig>(ruleConfigs) : new List<FestivalDateRuleConfig>();
            extensions = extensionAssets != null ? new List<ScriptableObject>(extensionAssets) : new List<ScriptableObject>();
        }
    }
}
