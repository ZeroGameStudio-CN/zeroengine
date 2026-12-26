using System;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public enum ZEQuestIssueSeverity
    {
        Blocker,
        Error,
        Warning,
        Info
    }

    public enum ZEQuestIssueKind
    {
        QuestConfig,
        Condition,
        Reward,
        Trigger,
        Localization,
        Dependency,
        RuntimeReference,
        ProjectPolicy
    }

    public readonly struct ZEQuestIssue
    {
        public ZEQuestIssue(
            ZEQuestIssueSeverity severity,
            ZEQuestIssueKind kind,
            string questId,
            string message,
            string sourceId = "",
            string assetPath = "",
            string objectPath = "",
            string suggestedAction = "",
            bool canAutoFix = false,
            string fixActionId = "")
        {
            Severity = severity;
            Kind = kind;
            QuestId = questId ?? string.Empty;
            Message = message ?? string.Empty;
            SourceId = sourceId ?? string.Empty;
            AssetPath = assetPath ?? string.Empty;
            ObjectPath = objectPath ?? string.Empty;
            SuggestedAction = suggestedAction ?? string.Empty;
            CanAutoFix = canAutoFix;
            FixActionId = fixActionId ?? string.Empty;
        }

        public ZEQuestIssueSeverity Severity { get; }
        public ZEQuestIssueKind Kind { get; }
        public string QuestId { get; }
        public string Message { get; }
        public string SourceId { get; }
        public string AssetPath { get; }
        public string ObjectPath { get; }
        public string SuggestedAction { get; }
        public bool CanAutoFix { get; }
        public string FixActionId { get; }

        public static ZEQuestIssue Create(
            ZEQuestIssueSeverity severity,
            ZEQuestIssueKind kind,
            string questId,
            string message)
        {
            return new ZEQuestIssue(severity, kind, questId, message);
        }

        public ZEQuestIssue WithSeverity(ZEQuestIssueSeverity severity)
        {
            return new ZEQuestIssue(
                severity,
                Kind,
                QuestId,
                Message,
                SourceId,
                AssetPath,
                ObjectPath,
                SuggestedAction,
                CanAutoFix,
                FixActionId);
        }

        public override string ToString()
        {
            return string.IsNullOrWhiteSpace(QuestId)
                ? $"[{Severity}] {Kind}: {Message}"
                : $"[{Severity}] {Kind} {QuestId}: {Message}";
        }
    }
}
