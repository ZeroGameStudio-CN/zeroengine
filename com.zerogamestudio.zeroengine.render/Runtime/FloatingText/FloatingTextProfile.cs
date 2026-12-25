using System;
using UnityEngine;
using ZeroEngine.GameFeel;

namespace ZeroEngine.FloatingText
{
    /// <summary>
    /// Continuous density response & hero-focus scaling locked at spawn so high-density combat keeps every target's
    /// hero hit crisp in front while background hits stay abundant without crowding.
    /// </summary>
    [Serializable]
    public sealed class FloatingTextCrowdSettings
    {
        [Range(.5f, 1.5f), Tooltip("每目标主暴击缩放倍率（默认 1.06 强化主角地位）。")]
        public float FocusCritScale = 1.06f;
        [Range(.5f, 1.2f), Tooltip("普通密度下的次级暴击缩放倍率。")]
        public float SecondaryCritScaleNormal = .92f;
        [Range(.5f, 1.2f), Tooltip("满密度下的次级暴击缩放倍率（配合 1.65 基准让主暴击比背景大 ~1.56×，彻底不糊墙）。")]
        public float SecondaryCritScaleCrowd = .68f;
        [Range(.5f, 1.2f)] public float NormalScaleNormal = 1.00f;
        [Range(.5f, 1.2f)] public float NormalScaleCrowd = .82f;
        [Min(0), Tooltip("同屏可见伤害字数达到此值时，非主击大数字启用紧凑缩写并省去重复图标（默认 30 与 CrowdStart 对齐，0 表示禁用）。")]
        public int CompactBackgroundThreshold = 30;
        [Min(1000f), Tooltip("紧凑背景缩写的最小绝对值（默认 10000，把满卡 5 位数背景缩为 40.2K 腾出横向空间）。")]
        public double CompactBackgroundMinValue = 10000d;
        [Tooltip("高密背景暴击（非主击且达到紧凑阈值）省略爆炸前缀图标，把视觉焦距留给主暴击。")]
        public bool OmitBackgroundCritAffixInCrowd = true;

        public void CopyTo(FloatingTextCrowdSettings target)
        {
            if (target == null) return;
            target.FocusCritScale = Mathf.Clamp(FocusCritScale, .5f, 1.5f);
            target.SecondaryCritScaleNormal = Mathf.Clamp(SecondaryCritScaleNormal, .5f, 1.2f);
            target.SecondaryCritScaleCrowd = Mathf.Clamp(SecondaryCritScaleCrowd, .5f, 1.2f);
            target.NormalScaleNormal = Mathf.Clamp(NormalScaleNormal, .5f, 1.2f);
            target.NormalScaleCrowd = Mathf.Clamp(NormalScaleCrowd, .5f, 1.2f);
            target.CompactBackgroundThreshold = Mathf.Max(0, CompactBackgroundThreshold);
            target.CompactBackgroundMinValue = Math.Max(1000d, CompactBackgroundMinValue);
            target.OmitBackgroundCritAffixInCrowd = OmitBackgroundCritAffixInCrowd;
        }
    }

    /// <summary>
    /// Authorable system-wide layout, density, hero-focus and coalescing profile for <see cref="FloatingTextSystem"/>.
    /// Editing values in the Inspector bumps <see cref="Version"/> so live PlayMode sessions hot-apply changes
    /// without restarting.
    /// </summary>
    [CreateAssetMenu(fileName = "FloatingTextProfile", menuName = "ZeroEngine/Floating Text/Profile", order = 411)]
    public sealed class FloatingTextProfile : ScriptableObject
    {
        [Header("屏幕布局")]
        public FloatingTextLayoutSettings Layout = new()
        {
            Mode = FloatingTextLayoutMode.Scatter,
            MaxPerGroup = 9,
            MinReadableSeconds = .22f,
            CapProtectedOverflow = true,
            ScatterAssist = true,
            ScatterGapPixels = 6f,
            ScatterMaxHorizontalNudgePixels = 48f,
            ScatterGridPixels = 8f,
            ScatterCandidateCount = 12,
            TargetHeadPaddingPixels = 12f,
            CrowdStart = 30,
            CrowdFull = 60,
            FocusHoldSeconds = .22f,
            FocusHoldCrowdSeconds = .52f,
            ClampToScreen = true,
        };

        [Min(0f), Tooltip("屏幕安全边距（1080p 参考像素）。")]
        public float SafeMarginPixels = 24f;

        [Header("高密分层与主角保护")]
        public FloatingTextCrowdSettings Crowd = new();

        [Header("合并与高密度阈值")]
        [Min(0f), Tooltip("默认同源合并窗口（秒）；越小出字越多，0 表示默认不自动合并。")]
        public float DefaultMergeWindowSeconds = .10f;
        [Min(0), Tooltip("全局同屏活跃飘字超过此值时自动合流（0 表示关闭自动合流；推荐 56 兼顾丰富度与可读性，合批可撑到 180+）。")]
        public int HighDensityThreshold = 56;
        [Min(0f), Tooltip("进入高密度合流后的最小合并窗口（秒）。")]
        public float HighDensityMinWindowSeconds = .35f;
        [Min(0f), Tooltip("进入高密度合流后的最小跳字刷新间隔（秒）。")]
        public float HighDensityMinRefreshSeconds = .08f;

        [Header("合批池容量")]
        [Min(16)] public int InitialCapacity = 256;
        [Min(32)] public int MaxCapacity = 1024;

        [NonSerialized] private int version = 1;
        /// <summary>Monotonically incremented whenever the profile changes in the Editor or at runtime.</summary>
        public int Version => version;

        public void MarkChanged() => version = version == int.MaxValue ? 1 : version + 1;

        private void OnValidate()
        {
            SafeMarginPixels = Mathf.Max(0f, SafeMarginPixels);
            DefaultMergeWindowSeconds = Mathf.Max(0f, DefaultMergeWindowSeconds);
            HighDensityThreshold = Mathf.Max(0, HighDensityThreshold);
            HighDensityMinWindowSeconds = Mathf.Max(0f, HighDensityMinWindowSeconds);
            HighDensityMinRefreshSeconds = Mathf.Max(0f, HighDensityMinRefreshSeconds);
            InitialCapacity = Mathf.Max(16, InitialCapacity);
            MaxCapacity = Mathf.Max(InitialCapacity, MaxCapacity);
            if (Layout != null)
            {
                Layout.MaxPerGroup = Mathf.Max(1, Layout.MaxPerGroup);
                Layout.MinReadableSeconds = Mathf.Max(0f, Layout.MinReadableSeconds);
                Layout.ScatterGapPixels = Mathf.Max(0f, Layout.ScatterGapPixels);
                Layout.ScatterMaxHorizontalNudgePixels = Mathf.Max(0f, Layout.ScatterMaxHorizontalNudgePixels);
                Layout.ScatterCandidateCount = Mathf.Max(1, Layout.ScatterCandidateCount);
                Layout.CrowdStart = Mathf.Max(0, Layout.CrowdStart);
                Layout.CrowdFull = Mathf.Max(Layout.CrowdStart + 1, Layout.CrowdFull);
                Layout.FocusHoldSeconds = Mathf.Max(0f, Layout.FocusHoldSeconds);
                Layout.FocusHoldCrowdSeconds = Mathf.Max(Layout.FocusHoldSeconds, Layout.FocusHoldCrowdSeconds);
            }
            Crowd ??= new FloatingTextCrowdSettings();
            MarkChanged();
        }

        /// <summary>Copies every layout setting field onto <paramref name="target"/> without allocating.</summary>
        public void ApplyLayoutTo(FloatingTextLayoutSettings target)
        {
            if (target == null || Layout == null) return;
            target.Mode = Layout.Mode;
            target.MaxPerGroup = Mathf.Max(1, Layout.MaxPerGroup);
            target.SpacingPixels = Layout.SpacingPixels;
            target.MinSpacingPixels = Layout.MinSpacingPixels;
            target.PrioritySpacingPixels = Layout.PrioritySpacingPixels;
            target.GroupPaddingPixels = Layout.GroupPaddingPixels;
            target.MaxSideNudgePixels = Layout.MaxSideNudgePixels;
            target.TargetHeadPaddingPixels = Layout.TargetHeadPaddingPixels;
            target.MinReadableSeconds = Mathf.Max(0f, Layout.MinReadableSeconds);
            target.CapProtectedOverflow = Layout.CapProtectedOverflow;
            target.ScatterAssist = Layout.ScatterAssist;
            target.ScatterGapPixels = Mathf.Max(0f, Layout.ScatterGapPixels);
            target.ScatterMaxHorizontalNudgePixels = Mathf.Max(0f, Layout.ScatterMaxHorizontalNudgePixels);
            target.ScatterGridPixels = Mathf.Max(1f, Layout.ScatterGridPixels);
            target.ScatterCandidateCount = Mathf.Max(1, Layout.ScatterCandidateCount);
            target.CrowdStart = Mathf.Max(0, Layout.CrowdStart);
            target.CrowdFull = Mathf.Max(target.CrowdStart + 1, Layout.CrowdFull);
            target.FocusHoldSeconds = Mathf.Max(0f, Layout.FocusHoldSeconds);
            target.FocusHoldCrowdSeconds = Mathf.Max(target.FocusHoldSeconds, Layout.FocusHoldCrowdSeconds);
            target.ResolveAcrossGroups = Layout.ResolveAcrossGroups;
            target.ClampToScreen = Layout.ClampToScreen;
        }

        public void ApplyCrowdTo(FloatingTextCrowdSettings target) => Crowd?.CopyTo(target);
    }
}
