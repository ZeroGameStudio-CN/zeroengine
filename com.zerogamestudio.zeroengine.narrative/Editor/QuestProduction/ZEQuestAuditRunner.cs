using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public sealed class ZEQuestAuditRunner
    {
        public ZEQuestReport Run(ZEQuestAuditContext context)
        {
            var issues = new List<ZEQuestIssue>();
            var references = new List<ZEQuestReference>();
            var quests = LoadQuests(context, issues);

            AddProviderIssues(context, quests, issues);
            AddScannerResults(context, quests, references, issues);
            AddLocalizationIssues(context, quests, issues);
            var graph = new ZEQuestGraphBuilder().Build(
                quests,
                references,
                context?.GlobalLocalizationKeys);
            AddRange(issues, graph.Issues);

            var policy = context?.ReleasePolicy ?? new ZEQuestDefaultReleasePolicy();
            var mappedIssues = issues.Select(policy.MapIssue).ToArray();
            return new ZEQuestReport(quests, references, mappedIssues, graph);
        }

        private static IReadOnlyList<ZEQuestDescriptor> LoadQuests(
            ZEQuestAuditContext context,
            List<ZEQuestIssue> issues)
        {
            if (context?.QuestProvider == null)
            {
                issues.Add(ZEQuestIssue.Create(
                    ZEQuestIssueSeverity.Blocker,
                    ZEQuestIssueKind.QuestConfig,
                    string.Empty,
                    "Quest audit context has no descriptor provider."));
                return Array.Empty<ZEQuestDescriptor>();
            }

            return context.QuestProvider.GetQuests() ?? Array.Empty<ZEQuestDescriptor>();
        }

        private static void AddProviderIssues(
            ZEQuestAuditContext context,
            IReadOnlyList<ZEQuestDescriptor> quests,
            List<ZEQuestIssue> issues)
        {
            if (context?.QuestProvider == null)
                return;

            AddRange(issues, context.QuestProvider.GetIssues(quests));
        }

        private static void AddScannerResults(
            ZEQuestAuditContext context,
            IReadOnlyList<ZEQuestDescriptor> quests,
            List<ZEQuestReference> references,
            List<ZEQuestIssue> issues)
        {
            if (context?.ReferenceScanners == null)
                return;

            foreach (var scanner in context.ReferenceScanners)
            {
                if (scanner == null)
                    continue;

                var scannedReferences = scanner.Scan(quests) ?? Array.Empty<ZEQuestReference>();
                references.AddRange(scannedReferences.Where(reference => reference != null));
                AddRange(issues, scanner.GetIssues(quests, scannedReferences));
            }
        }

        private static void AddLocalizationIssues(
            ZEQuestAuditContext context,
            IReadOnlyList<ZEQuestDescriptor> quests,
            List<ZEQuestIssue> issues)
        {
            if (context == null)
                return;

            AddRange(issues, ZEQuestLocalizationAudit.BuildIssues(
                quests,
                context.LocalizationBackend,
                context.GlobalLocalizationKeys));
        }

        private static void AddRange(List<ZEQuestIssue> issues, IReadOnlyList<ZEQuestIssue> newIssues)
        {
            if (newIssues == null)
                return;

            issues.AddRange(newIssues);
        }
    }
}
