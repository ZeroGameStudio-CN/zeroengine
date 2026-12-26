using System;
using System.Collections.Generic;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public sealed class ZEQuestDescriptor
    {
        public string QuestId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string AssetPath { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Lifecycle { get; set; } = string.Empty;
        public string TitleLocalizationKey { get; set; } = string.Empty;
        public bool AutoSubmit { get; set; }
        public int RepetitionLimit { get; set; }
        public IReadOnlyList<ZEQuestObjectiveDescriptor> Objectives { get; set; } = Array.Empty<ZEQuestObjectiveDescriptor>();
        public IReadOnlyList<ZEQuestRewardDescriptor> Rewards { get; set; } = Array.Empty<ZEQuestRewardDescriptor>();
        public IReadOnlyList<ZEQuestDependency> Dependencies { get; set; } = Array.Empty<ZEQuestDependency>();
        public IReadOnlyList<ZEQuestMetadata> Metadata { get; set; } = Array.Empty<ZEQuestMetadata>();
    }

    public sealed class ZEQuestObjectiveDescriptor
    {
        public string ProgressKey { get; set; } = string.Empty;
        public string EventName { get; set; } = string.Empty;
        public string TargetId { get; set; } = string.Empty;
        public int RequiredCount { get; set; }
        public bool IsHidden { get; set; }
        public bool IsManualSignal { get; set; }
        public string ExpectedLocalizationKey { get; set; } = string.Empty;
    }

    public sealed class ZEQuestRewardDescriptor
    {
        public string Kind { get; set; } = string.Empty;
        public string SourceId { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
    }

    public sealed class ZEQuestDependency
    {
        public string Kind { get; set; } = string.Empty;
        public string QuestId { get; set; } = string.Empty;
        public string TargetQuestId { get; set; } = string.Empty;
        public string RequiredState { get; set; } = string.Empty;
    }

    public sealed class ZEQuestMetadata
    {
        public string Key { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
    }
}
