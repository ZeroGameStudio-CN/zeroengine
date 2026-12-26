namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public enum ZEQuestReferenceKind
    {
        Accept,
        Submit,
        Progress,
        Condition,
        StateGate,
        Unlock,
        Localization,
        Reward,
        External
    }

    public enum ZEQuestReferenceSourceKind
    {
        Unknown,
        Asset,
        Prefab,
        Dialogue,
        Code,
        ProjectConfig
    }

    public sealed class ZEQuestReference
    {
        public ZEQuestReferenceKind Kind { get; set; }
        public ZEQuestReferenceSourceKind SourceKind { get; set; }
        public string QuestId { get; set; } = string.Empty;
        public string EventName { get; set; } = string.Empty;
        public string TargetId { get; set; } = string.Empty;
        public string AssetPath { get; set; } = string.Empty;
        public string ObjectPath { get; set; } = string.Empty;
        public string ComponentType { get; set; } = string.Empty;
        public string SourceId { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }
}
