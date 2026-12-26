using System;
using System.Collections.Generic;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public enum ZEQuestNodeKind
    {
        Quest,
        Objective,
        Trigger,
        LocalizationKey,
        Reward,
        UnlockReference,
        ExternalReference
    }

    public enum ZEQuestEdgeKind
    {
        Requires,
        Next,
        Accepts,
        Submits,
        Progresses,
        Unlocks,
        Localizes,
        Rewards,
        References
    }

    public sealed class ZEQuestNode
    {
        public string Id { get; set; } = string.Empty;
        public ZEQuestNodeKind Kind { get; set; }
        public string QuestId { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public string AssetPath { get; set; } = string.Empty;
        public string ObjectPath { get; set; } = string.Empty;
    }

    public sealed class ZEQuestEdge
    {
        public string FromId { get; set; } = string.Empty;
        public string ToId { get; set; } = string.Empty;
        public ZEQuestEdgeKind Kind { get; set; }
        public string Label { get; set; } = string.Empty;
    }

    public sealed class ZEQuestGraph
    {
        public static readonly ZEQuestGraph Empty = new ZEQuestGraph(
            Array.Empty<ZEQuestNode>(),
            Array.Empty<ZEQuestEdge>(),
            Array.Empty<ZEQuestIssue>());

        public ZEQuestGraph(
            IReadOnlyList<ZEQuestNode> nodes,
            IReadOnlyList<ZEQuestEdge> edges,
            IReadOnlyList<ZEQuestIssue> issues)
        {
            Nodes = nodes ?? Array.Empty<ZEQuestNode>();
            Edges = edges ?? Array.Empty<ZEQuestEdge>();
            Issues = issues ?? Array.Empty<ZEQuestIssue>();
        }

        public IReadOnlyList<ZEQuestNode> Nodes { get; }
        public IReadOnlyList<ZEQuestEdge> Edges { get; }
        public IReadOnlyList<ZEQuestIssue> Issues { get; }
    }
}
