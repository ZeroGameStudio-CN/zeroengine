using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public sealed class ZEQuestReport
    {
        public ZEQuestReport(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IReadOnlyList<ZEQuestReference> references,
            IReadOnlyList<ZEQuestIssue> issues)
            : this(quests, references, issues, ZEQuestGraph.Empty)
        {
        }

        public ZEQuestReport(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IReadOnlyList<ZEQuestReference> references,
            IReadOnlyList<ZEQuestIssue> issues,
            ZEQuestGraph graph)
        {
            Quests = quests ?? Array.Empty<ZEQuestDescriptor>();
            References = references ?? Array.Empty<ZEQuestReference>();
            Issues = issues ?? Array.Empty<ZEQuestIssue>();
            Graph = graph ?? ZEQuestGraph.Empty;
        }

        public IReadOnlyList<ZEQuestDescriptor> Quests { get; }
        public IReadOnlyList<ZEQuestReference> References { get; }
        public IReadOnlyList<ZEQuestIssue> Issues { get; }
        public ZEQuestGraph Graph { get; }
        public bool HasBlockers => Issues.Any(issue => issue.Severity == ZEQuestIssueSeverity.Blocker);

        public int CountIssues(ZEQuestIssueSeverity severity)
        {
            return Issues.Count(issue => issue.Severity == severity);
        }
    }
}
