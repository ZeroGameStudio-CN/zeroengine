using System;
using System.Collections.Generic;
using System.Linq;
using ZeroEngine.World.Authoring;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldGraphWorkbenchModel
    {
        public const string RunValidationActionId = "worldgraph.run.validation";
        public const string RunGraduationActionId = "worldgraph.run.graduation";
        public const string RunAllMapsValidationActionId = "worldgraph.run.all_maps_validation";
        public const string OpenGraphActionId = "worldgraph.open.graph";
        public const string OpenSceneActionPrefix = "worldgraph.open.scene:";
        public const string OpenNavigationActionPrefix = "worldgraph.open.navigation:";

        public static WorldGraphWorkbenchSnapshot CreateSnapshot(string title, WorldGraphGraduationProfile profile,
            IEnumerable<AreaAuthoringIssue> issues, IEnumerable<WorldGraphWorkbenchAction> customActions, IEnumerable<WorldGraphWorkbenchRunRecord> history)
        {
            var sorted = (issues ?? Array.Empty<AreaAuthoringIssue>())
                .OrderByDescending(i => i.IsError).ThenBy(i => i.Code, StringComparer.Ordinal)
                .ThenBy(i => i.AssetPath, StringComparer.Ordinal).ThenBy(i => i.ContextId, StringComparer.Ordinal)
                .ThenBy(i => i.Message, StringComparer.Ordinal).ToArray();
            var cells = BuildCells(profile, sorted).ToArray();
            var links = profile?.Graph == null ? Array.Empty<WorldGraphWorkbenchLinkSummary>()
                : profile.Graph.TravelLinks.Where(l => l != null)
                    .OrderBy(l => l.LinkId, StringComparer.Ordinal)
                    .Select(l => new WorldGraphWorkbenchLinkSummary(l.LinkId, l.FromAnchorId, l.ToAnchorId, l.TravelMode, l.Bidirectional)).ToArray();

            return new WorldGraphWorkbenchSnapshot(
                string.IsNullOrWhiteSpace(title) ? "WorldGraph Workbench" : title.Trim(),
                profile?.Graph?.WorldGraphId, profile?.GraphAssetPath, profile?.ExpectedWorldGraphId, profile?.StartCellId, profile?.StartAnchorId,
                cells, links, sorted.Select(i => new WorldGraphWorkbenchIssueSummary(i)).ToArray(),
                BuildActions(profile, cells, customActions).ToArray(), history?.ToArray() ?? Array.Empty<WorldGraphWorkbenchRunRecord>(), DateTime.UtcNow);
        }

        private static IEnumerable<WorldGraphWorkbenchCellSummary> BuildCells(WorldGraphGraduationProfile p, IReadOnlyList<AreaAuthoringIssue> issues)
        {
            if (p?.Graph == null) yield break;
            foreach (var cell in p.Graph.EnumerateCells().OrderBy(c => c.CellId, StringComparer.Ordinal))
            {
                string scenePath = SafeGet(p.GetCellScenePath, cell), navPath = SafeGet(p.GetNavigationAssetPath, cell);
                yield return new WorldGraphWorkbenchCellSummary(cell.CellId, cell.DisplayName, cell.CellKind, cell.Layers, cell.BudgetWeight,
                    cell.SceneAddress, scenePath, navPath, cell.Anchors.Count, cell.StreamingBoundaries.Count, ResolveStatus(cell, scenePath, navPath, issues));
            }
        }

        private static IEnumerable<WorldGraphWorkbenchActionDescriptor> BuildActions(WorldGraphGraduationProfile p,
            IReadOnlyList<WorldGraphWorkbenchCellSummary> cells, IEnumerable<WorldGraphWorkbenchAction> customActions)
        {
            yield return new(RunValidationActionId, "Run Validation", "Run the current profile validation pass.", WorldGraphWorkbenchActionKind.RunValidation, WorldGraphWorkbenchActionRisk.None, string.Empty, false);
            yield return new(RunGraduationActionId, "Run Graduation", "Run the full graduation validation pass and record the result.", WorldGraphWorkbenchActionKind.RunGraduation, WorldGraphWorkbenchActionRisk.None, string.Empty, false);
            if (!string.IsNullOrWhiteSpace(p?.GraphAssetPath))
                yield return new(OpenGraphActionId, "Open Graph Asset", "Select the WorldGraph asset in the Project window.", WorldGraphWorkbenchActionKind.OpenAsset, WorldGraphWorkbenchActionRisk.None, p.GraphAssetPath, false);
            foreach (var cell in cells)
            {
                if (!string.IsNullOrWhiteSpace(cell.ScenePath))
                    yield return new(OpenSceneActionPrefix + cell.CellId, "Open Scene " + cell.CellId, "Open the authored scene for this world cell.", WorldGraphWorkbenchActionKind.OpenScene, WorldGraphWorkbenchActionRisk.OpensScene, cell.ScenePath, true);
                if (!string.IsNullOrWhiteSpace(cell.NavigationAssetPath))
                    yield return new(OpenNavigationActionPrefix + cell.CellId, "Open Nav " + cell.CellId, "Select the baked navigation asset for this world cell.", WorldGraphWorkbenchActionKind.OpenAsset, WorldGraphWorkbenchActionRisk.None, cell.NavigationAssetPath, false);
            }
            foreach (var a in customActions ?? Array.Empty<WorldGraphWorkbenchAction>()) yield return a.ToDescriptor();
        }

        private static WorldGraphWorkbenchCellStatus ResolveStatus(WorldCellDefinition cell, string scenePath, string navPath, IReadOnlyList<AreaAuthoringIssue> issues)
        {
            var status = WorldGraphWorkbenchCellStatus.Ready;
            foreach (var issue in issues)
            {
                bool affects = (!string.IsNullOrWhiteSpace(issue.ContextId) && string.Equals(issue.ContextId, cell.CellId, StringComparison.Ordinal))
                    || (!string.IsNullOrWhiteSpace(issue.AssetPath) && (string.Equals(issue.AssetPath, scenePath, StringComparison.Ordinal) || string.Equals(issue.AssetPath, navPath, StringComparison.Ordinal)))
                    || cell.Anchors.Any(a => a != null && issue.ContextId == a.AnchorId)
                    || cell.StreamingBoundaries.Any(b => b != null && issue.ContextId == b.BoundaryId);
                if (!affects) continue;
                if (issue.IsError) return WorldGraphWorkbenchCellStatus.Error;
                status = WorldGraphWorkbenchCellStatus.Warning;
            }
            return status;
        }

        private static string SafeGet(Func<WorldCellDefinition, string> getter, WorldCellDefinition cell)
        {
            if (getter == null || cell == null) return string.Empty;
            try { return getter(cell) ?? string.Empty; }
            catch (Exception ex) { return "ERROR: " + ex.Message; }
        }
    }
}
