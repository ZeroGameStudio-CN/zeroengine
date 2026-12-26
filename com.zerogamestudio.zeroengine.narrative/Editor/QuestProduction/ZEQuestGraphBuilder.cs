using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public sealed class ZEQuestGraphBuilder
    {
        public ZEQuestGraph Build(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IReadOnlyList<ZEQuestReference> references,
            IReadOnlyList<ZEQuestLocalizationKey> localizationKeys)
        {
            var nodes = new Dictionary<string, ZEQuestNode>(StringComparer.Ordinal);
            var edges = new List<ZEQuestEdge>();
            var issues = new List<ZEQuestIssue>();
            var safeQuests = quests ?? Array.Empty<ZEQuestDescriptor>();
            var safeReferences = references ?? Array.Empty<ZEQuestReference>();
            var questIds = new HashSet<string>(
                safeQuests
                    .Where(quest => quest != null && !string.IsNullOrWhiteSpace(quest.QuestId))
                    .Select(quest => quest.QuestId),
                StringComparer.Ordinal);

            AddQuestNodes(safeQuests, localizationKeys, nodes, edges, issues, questIds);
            AddReferenceNodes(safeReferences, nodes, edges, issues, questIds);
            DetectDependencyCycles(safeQuests, issues);

            return new ZEQuestGraph(nodes.Values.ToArray(), edges.ToArray(), issues.ToArray());
        }

        private static void AddQuestNodes(
            IReadOnlyList<ZEQuestDescriptor> quests,
            IReadOnlyList<ZEQuestLocalizationKey> localizationKeys,
            Dictionary<string, ZEQuestNode> nodes,
            List<ZEQuestEdge> edges,
            List<ZEQuestIssue> issues,
            HashSet<string> questIds)
        {
            foreach (var quest in quests)
            {
                if (quest == null || string.IsNullOrWhiteSpace(quest.QuestId))
                    continue;

                var questNodeId = QuestNodeId(quest.QuestId);
                AddNode(nodes, new ZEQuestNode
                {
                    Id = questNodeId,
                    Kind = ZEQuestNodeKind.Quest,
                    QuestId = quest.QuestId,
                    Label = string.IsNullOrWhiteSpace(quest.DisplayName) ? quest.QuestId : quest.DisplayName,
                    AssetPath = quest.AssetPath
                });

                AddObjectiveNodes(quest, questNodeId, nodes, edges);
                AddRewardNodes(quest, questNodeId, nodes, edges);
                AddDependencyEdges(quest, questNodeId, nodes, edges, issues, questIds);
            }

            foreach (var key in ZEQuestLocalizationAudit.EnumerateExpectedKeys(quests, localizationKeys))
                AddLocalizationNodeAndEdge(key, nodes, edges);
        }

        private static void AddObjectiveNodes(
            ZEQuestDescriptor quest,
            string questNodeId,
            Dictionary<string, ZEQuestNode> nodes,
            List<ZEQuestEdge> edges)
        {
            if (quest.Objectives == null)
                return;

            foreach (var objective in quest.Objectives)
            {
                if (objective == null || string.IsNullOrWhiteSpace(objective.ProgressKey))
                    continue;

                var objectiveNodeId = ObjectiveNodeId(quest.QuestId, objective.ProgressKey);
                AddNode(nodes, new ZEQuestNode
                {
                    Id = objectiveNodeId,
                    Kind = ZEQuestNodeKind.Objective,
                    QuestId = quest.QuestId,
                    Label = objective.ProgressKey
                });
                AddEdge(edges, questNodeId, objectiveNodeId, ZEQuestEdgeKind.Requires, objective.EventName);
            }
        }

        private static void AddRewardNodes(
            ZEQuestDescriptor quest,
            string questNodeId,
            Dictionary<string, ZEQuestNode> nodes,
            List<ZEQuestEdge> edges)
        {
            if (quest.Rewards == null)
                return;

            foreach (var reward in quest.Rewards)
            {
                if (reward == null || string.IsNullOrWhiteSpace(reward.Kind))
                    continue;

                var rewardNodeId = $"reward:{quest.QuestId}:{reward.Kind}:{reward.SourceId}";
                AddNode(nodes, new ZEQuestNode
                {
                    Id = rewardNodeId,
                    Kind = ZEQuestNodeKind.Reward,
                    QuestId = quest.QuestId,
                    Label = string.IsNullOrWhiteSpace(reward.Summary) ? reward.Kind : reward.Summary
                });
                AddEdge(edges, questNodeId, rewardNodeId, ZEQuestEdgeKind.Rewards, reward.Kind);
            }
        }

        private static void AddDependencyEdges(
            ZEQuestDescriptor quest,
            string questNodeId,
            Dictionary<string, ZEQuestNode> nodes,
            List<ZEQuestEdge> edges,
            List<ZEQuestIssue> issues,
            HashSet<string> questIds)
        {
            if (quest.Dependencies == null)
                return;

            foreach (var dependency in quest.Dependencies)
            {
                if (dependency == null || string.IsNullOrWhiteSpace(dependency.TargetQuestId))
                    continue;

                if (!questIds.Contains(dependency.TargetQuestId))
                {
                    issues.Add(new ZEQuestIssue(
                        ZEQuestIssueSeverity.Error,
                        ZEQuestIssueKind.Dependency,
                        quest.QuestId,
                        $"Missing dependency target QuestId: {dependency.TargetQuestId}",
                        dependency.Kind,
                        quest.AssetPath));
                    continue;
                }

                var targetNodeId = QuestNodeId(dependency.TargetQuestId);
                AddNode(nodes, new ZEQuestNode
                {
                    Id = targetNodeId,
                    Kind = ZEQuestNodeKind.Quest,
                    QuestId = dependency.TargetQuestId,
                    Label = dependency.TargetQuestId
                });
                AddEdge(
                    edges,
                    questNodeId,
                    targetNodeId,
                    string.Equals(dependency.Kind, "NextQuest", StringComparison.Ordinal)
                        ? ZEQuestEdgeKind.Next
                        : ZEQuestEdgeKind.Requires,
                    dependency.RequiredState);
            }
        }

        private static void AddLocalizationNodeAndEdge(
            ZEQuestLocalizationKey key,
            Dictionary<string, ZEQuestNode> nodes,
            List<ZEQuestEdge> edges)
        {
            if (string.IsNullOrWhiteSpace(key.Key))
                return;

            var localizationNodeId = LocalizationNodeId(key.Key);
            AddNode(nodes, new ZEQuestNode
            {
                Id = localizationNodeId,
                Kind = ZEQuestNodeKind.LocalizationKey,
                QuestId = key.QuestId,
                Label = key.Key,
                ObjectPath = key.SourceId
            });

            if (string.IsNullOrWhiteSpace(key.QuestId))
                return;

            var fromNodeId = key.Kind == ZEQuestLocalizationKeyKind.Objective
                ? ObjectiveNodeId(key.QuestId, key.SourceId)
                : QuestNodeId(key.QuestId);
            AddEdge(edges, fromNodeId, localizationNodeId, ZEQuestEdgeKind.Localizes, key.Kind.ToString());
        }

        private static void AddReferenceNodes(
            IReadOnlyList<ZEQuestReference> references,
            Dictionary<string, ZEQuestNode> nodes,
            List<ZEQuestEdge> edges,
            List<ZEQuestIssue> issues,
            HashSet<string> questIds)
        {
            foreach (var reference in references)
            {
                if (reference == null)
                    continue;

                var referenceNodeId = ReferenceNodeId(reference);
                AddNode(nodes, new ZEQuestNode
                {
                    Id = referenceNodeId,
                    Kind = ToNodeKind(reference),
                    QuestId = reference.QuestId,
                    Label = string.IsNullOrWhiteSpace(reference.Message) ? reference.Kind.ToString() : reference.Message,
                    AssetPath = reference.AssetPath,
                    ObjectPath = reference.ObjectPath
                });

                if (!string.IsNullOrWhiteSpace(reference.QuestId))
                {
                    if (questIds.Contains(reference.QuestId))
                    {
                        AddEdge(edges, referenceNodeId, QuestNodeId(reference.QuestId), ToEdgeKind(reference.Kind), reference.EventName);
                    }
                    else
                    {
                        issues.Add(new ZEQuestIssue(
                            ZEQuestIssueSeverity.Error,
                            ZEQuestIssueKind.RuntimeReference,
                            reference.QuestId,
                            $"Reference points to missing QuestId: {reference.QuestId}",
                            reference.SourceId,
                            reference.AssetPath,
                            reference.ObjectPath));
                    }
                }
            }
        }

        private static void DetectDependencyCycles(
            IReadOnlyList<ZEQuestDescriptor> quests,
            List<ZEQuestIssue> issues)
        {
            var dependencyMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var quest in quests)
            {
                if (quest == null || string.IsNullOrWhiteSpace(quest.QuestId) || quest.Dependencies == null)
                    continue;

                foreach (var dependency in quest.Dependencies)
                {
                    if (dependency == null || string.IsNullOrWhiteSpace(dependency.TargetQuestId))
                        continue;

                    if (!dependencyMap.TryGetValue(quest.QuestId, out var targets))
                    {
                        targets = new List<string>();
                        dependencyMap[quest.QuestId] = targets;
                    }

                    targets.Add(dependency.TargetQuestId);
                }
            }

            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var stack = new List<string>();
            foreach (var questId in dependencyMap.Keys)
                VisitDependency(questId, dependencyMap, visiting, visited, stack, issues);
        }

        private static void VisitDependency(
            string questId,
            Dictionary<string, List<string>> dependencyMap,
            HashSet<string> visiting,
            HashSet<string> visited,
            List<string> stack,
            List<ZEQuestIssue> issues)
        {
            if (visited.Contains(questId))
                return;

            if (!visiting.Add(questId))
            {
                var cycleStart = stack.IndexOf(questId);
                var cycle = cycleStart >= 0
                    ? string.Join(" -> ", stack.Skip(cycleStart).Concat(new[] { questId }))
                    : questId;
                issues.Add(new ZEQuestIssue(
                    ZEQuestIssueSeverity.Error,
                    ZEQuestIssueKind.Dependency,
                    questId,
                    $"Quest dependency cycle: {cycle}",
                    questId));
                return;
            }

            stack.Add(questId);
            if (dependencyMap.TryGetValue(questId, out var targets))
            {
                foreach (var target in targets)
                    VisitDependency(target, dependencyMap, visiting, visited, stack, issues);
            }

            stack.RemoveAt(stack.Count - 1);
            visiting.Remove(questId);
            visited.Add(questId);
        }

        private static ZEQuestNodeKind ToNodeKind(ZEQuestReference reference)
        {
            switch (reference.Kind)
            {
                case ZEQuestReferenceKind.Unlock:
                    return ZEQuestNodeKind.UnlockReference;
                case ZEQuestReferenceKind.Localization:
                    return ZEQuestNodeKind.LocalizationKey;
                case ZEQuestReferenceKind.Reward:
                    return ZEQuestNodeKind.Reward;
                case ZEQuestReferenceKind.Accept:
                case ZEQuestReferenceKind.Submit:
                case ZEQuestReferenceKind.Progress:
                case ZEQuestReferenceKind.Condition:
                case ZEQuestReferenceKind.StateGate:
                    return ZEQuestNodeKind.Trigger;
                default:
                    return ZEQuestNodeKind.ExternalReference;
            }
        }

        private static ZEQuestEdgeKind ToEdgeKind(ZEQuestReferenceKind kind)
        {
            switch (kind)
            {
                case ZEQuestReferenceKind.Accept:
                    return ZEQuestEdgeKind.Accepts;
                case ZEQuestReferenceKind.Submit:
                    return ZEQuestEdgeKind.Submits;
                case ZEQuestReferenceKind.Progress:
                    return ZEQuestEdgeKind.Progresses;
                case ZEQuestReferenceKind.Unlock:
                    return ZEQuestEdgeKind.Unlocks;
                case ZEQuestReferenceKind.Localization:
                    return ZEQuestEdgeKind.Localizes;
                case ZEQuestReferenceKind.Reward:
                    return ZEQuestEdgeKind.Rewards;
                default:
                    return ZEQuestEdgeKind.References;
            }
        }

        private static void AddNode(Dictionary<string, ZEQuestNode> nodes, ZEQuestNode node)
        {
            if (node == null || string.IsNullOrWhiteSpace(node.Id) || nodes.ContainsKey(node.Id))
                return;

            nodes.Add(node.Id, node);
        }

        private static void AddEdge(
            List<ZEQuestEdge> edges,
            string fromId,
            string toId,
            ZEQuestEdgeKind kind,
            string label)
        {
            if (string.IsNullOrWhiteSpace(fromId) || string.IsNullOrWhiteSpace(toId))
                return;

            edges.Add(new ZEQuestEdge
            {
                FromId = fromId,
                ToId = toId,
                Kind = kind,
                Label = label ?? string.Empty
            });
        }

        private static string QuestNodeId(string questId)
        {
            return $"quest:{questId}";
        }

        private static string ObjectiveNodeId(string questId, string progressKey)
        {
            return $"objective:{questId}:{progressKey}";
        }

        private static string LocalizationNodeId(string key)
        {
            return $"loc:{key}";
        }

        private static string ReferenceNodeId(ZEQuestReference reference)
        {
            return $"reference:{reference.SourceKind}:{reference.AssetPath}:{reference.ObjectPath}:{reference.Kind}:{reference.EventName}:{reference.TargetId}:{reference.QuestId}";
        }
    }
}
