using System;
using System.Collections.Generic;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public static class ZEQuestLocalizationAudit
    {
        public static IReadOnlyList<ZEQuestLocalizationKey> EnumerateExpectedKeys(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IReadOnlyList<ZEQuestLocalizationKey> globalKeys = null)
        {
            var keys = new List<ZEQuestLocalizationKey>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            if (quests != null)
            {
                foreach (var quest in quests)
                {
                    if (quest == null)
                        continue;

                    AddKey(
                        keys,
                        seen,
                        quest.TitleLocalizationKey,
                        quest.QuestId,
                        ZEQuestLocalizationKeyKind.Title,
                        quest.AssetPath);

                    if (quest.Objectives == null)
                        continue;

                    foreach (var objective in quest.Objectives)
                    {
                        if (objective == null || objective.IsHidden)
                            continue;

                        AddKey(
                            keys,
                            seen,
                            objective.ExpectedLocalizationKey,
                            quest.QuestId,
                            ZEQuestLocalizationKeyKind.Objective,
                            objective.ProgressKey);
                    }
                }
            }

            if (globalKeys != null)
            {
                foreach (var key in globalKeys)
                {
                    if (string.IsNullOrWhiteSpace(key.Key) || !seen.Add(key.Key))
                        continue;

                    keys.Add(key);
                }
            }

            return keys;
        }

        public static IReadOnlyList<ZEQuestIssue> BuildIssues(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IZEQuestLocalizationBackend backend,
            IReadOnlyList<ZEQuestLocalizationKey> globalKeys = null)
        {
            if (backend == null)
                return Array.Empty<ZEQuestIssue>();

            var issues = new List<ZEQuestIssue>();
            foreach (var key in EnumerateExpectedKeys(quests, globalKeys))
            {
                var status = backend.GetStatus(key);
                if (!status.HasKey)
                {
                    issues.Add(new ZEQuestIssue(
                        ZEQuestIssueSeverity.Error,
                        ZEQuestIssueKind.Localization,
                        key.QuestId,
                        $"Missing localization key: {key.Key}",
                        key.SourceId));
                    continue;
                }

                if (!status.HasText)
                {
                    issues.Add(new ZEQuestIssue(
                        ZEQuestIssueSeverity.Error,
                        ZEQuestIssueKind.Localization,
                        key.QuestId,
                        $"Missing localization text: {key.Key}",
                        key.SourceId));
                }
            }

            return issues;
        }

        public static ZEQuestLocalizationSyncResult EnsureExpectedKeys(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IZEQuestLocalizationBackend backend,
            IReadOnlyList<ZEQuestLocalizationKey> globalKeys,
            ZEQuestLocalizationSyncMode mode)
        {
            if (backend == null)
                return ZEQuestLocalizationSyncResult.Empty;

            return backend.EnsureKeys(EnumerateExpectedKeys(quests, globalKeys), mode);
        }

        private static void AddKey(
            List<ZEQuestLocalizationKey> keys,
            HashSet<string> seen,
            string key,
            string questId,
            ZEQuestLocalizationKeyKind kind,
            string sourceId)
        {
            if (string.IsNullOrWhiteSpace(key) || !seen.Add(key))
                return;

            keys.Add(new ZEQuestLocalizationKey(key, questId, kind, sourceId));
        }
    }
}
