using System;
using System.Collections.Generic;
using System.Linq;
using ZeroEngine.World.Authoring;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldGraphGraduationRunner
    {
        public static IReadOnlyList<AreaAuthoringIssue> Validate(WorldGraphGraduationProfile profile)
        {
            if (profile == null) return new[] { Error("WORLD_GRADUATION_PROFILE_MISSING", "WorldGraph graduation profile is missing.") };
            var issues = new List<AreaAuthoringIssue>();
            issues.AddRange(WorldGraphValidator.Validate(profile.Graph, WorldGraphValidationOptions.StrictProduction));
            if (profile.ConnectionNetwork != null) issues.AddRange(WorldGraphConnectionValidator.Validate(profile.ConnectionNetwork, profile.ConnectedGraphsById));
            issues.AddRange(ValidateRuntimeBindings(profile));
            issues.AddRange(ValidateTravelCoverage(profile));
            issues.AddRange(WorldAddressablesBindingValidator.Validate(profile));
            issues.AddRange(WorldSceneContractValidator.Validate(profile));
            issues.AddRange(WorldNavigationBindingValidator.Validate(profile));
            return SortIssues(issues);
        }

        /// <summary>多地图统一毕业校验：逐图校验 + 跨图 ID/Cell/SceneAddress 冲突检测 + 跨图连接网全网校验。</summary>
        public static IReadOnlyList<AreaAuthoringIssue> ValidateAll(IEnumerable<WorldGraphGraduationProfile> profiles, WorldGraphConnectionNetworkSO connectionNetwork = null)
        {
            var list = (profiles ?? Array.Empty<WorldGraphGraduationProfile>()).Where(p => p != null).ToArray();
            if (list.Length == 0) return new[] { Error("WORLD_GRADUATION_PROFILE_MISSING", "No WorldGraph graduation profiles were provided.") };

            var issues = new List<AreaAuthoringIssue>();
            var graphsById = new Dictionary<string, WorldGraphSO>(StringComparer.Ordinal);
            var cellIds = new HashSet<string>(StringComparer.Ordinal);
            var sceneAddresses = new HashSet<string>(StringComparer.Ordinal);
            WorldGraphConnectionNetworkSO sharedNetwork = connectionNetwork;

            foreach (var profile in list)
            {
                issues.AddRange(Validate(profile));
                sharedNetwork ??= profile.ConnectionNetwork;
                var graph = profile.Graph;
                if (graph == null) continue;
                if (!string.IsNullOrWhiteSpace(graph.WorldGraphId) && !graphsById.TryAdd(graph.WorldGraphId, graph))
                    issues.Add(Error("WORLD_GRADUATION_DUPLICATE_GRAPH_ID", $"Duplicate WorldGraph id across multi-map catalog: {graph.WorldGraphId}.", profile.GraphAssetPath, graph.WorldGraphId));
                foreach (var cell in graph.EnumerateCells())
                {
                    if (!string.IsNullOrWhiteSpace(cell.CellId) && !cellIds.Add(cell.CellId))
                        issues.Add(Error("WORLD_GRADUATION_CROSS_MAP_CELL_ID_DUPLICATE", $"Duplicate Cell id across maps: {cell.CellId}.", profile.GraphAssetPath, cell.CellId));
                    if (!string.IsNullOrWhiteSpace(cell.SceneAddress) && !sceneAddresses.Add(cell.SceneAddress))
                        issues.Add(Error("WORLD_GRADUATION_CROSS_MAP_SCENE_ADDRESS_DUPLICATE", $"Duplicate Scene address across maps: {cell.SceneAddress}.", profile.GraphAssetPath, cell.SceneAddress));
                }
            }

            if (sharedNetwork != null) issues.AddRange(WorldGraphConnectionValidator.Validate(sharedNetwork, graphsById));
            return SortIssues(issues);
        }

        private static IEnumerable<AreaAuthoringIssue> ValidateRuntimeBindings(WorldGraphGraduationProfile p)
        {
            var g = p.Graph;
            if (g == null) { yield return Error("WORLD_GRADUATION_GRAPH_MISSING", "WorldGraph asset is missing.", p.GraphAssetPath); yield break; }
            if (!string.IsNullOrWhiteSpace(p.ExpectedWorldGraphId) && !string.Equals(g.WorldGraphId, p.ExpectedWorldGraphId, StringComparison.Ordinal))
                yield return Error("WORLD_GRADUATION_GRAPH_ID_MISMATCH", $"WorldGraph id must be {p.ExpectedWorldGraphId}, but found {g.WorldGraphId}.", p.GraphAssetPath, g.WorldGraphId);
            var startCell = g.FindCell(p.StartCellId);
            if (!string.IsNullOrWhiteSpace(p.StartCellId) && startCell == null)
            { yield return Error("WORLD_GRADUATION_START_CELL_MISSING", $"Start cell is missing: {p.StartCellId}.", p.GraphAssetPath, p.StartCellId); yield break; }
            var startAnchor = g.FindAnchor(p.StartAnchorId);
            if (!string.IsNullOrWhiteSpace(p.StartAnchorId) && startAnchor == null)
            { yield return Error("WORLD_GRADUATION_START_ANCHOR_MISSING", $"Start anchor is missing: {p.StartAnchorId}.", p.GraphAssetPath, p.StartAnchorId); yield break; }
            if (startCell != null && startAnchor != null && !startCell.ContainsAnchor(startAnchor.AnchorId))
                yield return Error("WORLD_GRADUATION_START_ANCHOR_WRONG_CELL", $"Start anchor {p.StartAnchorId} must belong to start cell {p.StartCellId}.", p.GraphAssetPath, p.StartAnchorId);
        }

        private static IEnumerable<AreaAuthoringIssue> ValidateTravelCoverage(WorldGraphGraduationProfile p)
        {
            var g = p.Graph;
            if (g == null) yield break;
            var links = g.TravelLinks.Where(l => l != null).ToArray();
            foreach (var mode in p.RequiredTravelModes)
                if (!links.Any(l => l.TravelMode == mode))
                    yield return Error("WORLD_GRADUATION_REQUIRED_TRAVEL_MODE_MISSING", $"WorldGraph must include {mode} travel.", p.GraphAssetPath, mode.ToString());

            var nav = new WorldNavigationService(g);
            foreach (var link in links)
            {
                foreach (var issue in ValidateRoute(g, p, nav, link, link.FromAnchorId)) yield return issue;
                if (link.Bidirectional) foreach (var issue in ValidateRoute(g, p, nav, link, link.ToAnchorId)) yield return issue;
            }

            if (links.Any(l => l.TravelMode == WorldTravelMode.SeamlessInterior)
                && !links.Any(l => l.TravelMode == WorldTravelMode.SeamlessInterior
                    && (g.FindCellContainingAnchor(l.FromAnchorId)?.CellKind == WorldCellKind.Interior || g.FindCellContainingAnchor(l.ToAnchorId)?.CellKind == WorldCellKind.Interior)))
                yield return Error("WORLD_GRADUATION_INTERIOR_LINK_NO_INTERIOR_CELL", "At least one SeamlessInterior link must connect to an interior cell.", p.GraphAssetPath);
        }

        private static IEnumerable<AreaAuthoringIssue> ValidateRoute(WorldGraphSO g, WorldGraphGraduationProfile p, WorldNavigationService nav, WorldTravelLinkDefinition link, string fromId)
        {
            var route = nav.ValidateTravelLink(link.LinkId, fromId, requireNavigationReady: false);
            if (!route.Succeeded)
                yield return Error("WORLD_GRADUATION_TRAVEL_ROUTE_INVALID", $"Travel link {link.LinkId} must route from {fromId}: {route.Status} {route.Message}", p.GraphAssetPath, link.LinkId);
            if (link.TravelMode != WorldTravelMode.SeamlessWalk) yield break;
            var src = g.FindCellContainingAnchor(fromId);
            if (src == null) { yield return Error("WORLD_GRADUATION_SEAMLESS_WALK_SOURCE_CELL_MISSING", $"Seamless walk source anchor is not owned by any cell: {fromId}.", p.GraphAssetPath, fromId); yield break; }
            var dstId = string.Equals(fromId, link.FromAnchorId, StringComparison.Ordinal) ? link.ToAnchorId : link.FromAnchorId;
            var dst = g.FindCellContainingAnchor(dstId);
            if (dst == null) { yield return Error("WORLD_GRADUATION_SEAMLESS_WALK_TARGET_CELL_MISSING", $"Seamless walk target anchor is not owned by any cell: {dstId}.", p.GraphAssetPath, dstId); yield break; }
            if (!src.StreamingBoundaries.Any(b => b != null && b.TargetCellIds.Contains(dst.CellId)))
                yield return Error("WORLD_GRADUATION_SEAMLESS_WALK_BOUNDARY_MISSING", $"Seamless walk link {link.LinkId} must stream target cell {dst.CellId} from source cell {src.CellId}.", p.GraphAssetPath, link.LinkId);
        }

        private static IReadOnlyList<AreaAuthoringIssue> SortIssues(IEnumerable<AreaAuthoringIssue> issues) =>
            issues.OrderBy(i => i.Code, StringComparer.Ordinal).ThenBy(i => i.AssetPath, StringComparer.Ordinal)
                .ThenBy(i => i.ContextId, StringComparer.Ordinal).ThenBy(i => i.Message, StringComparer.Ordinal).ToArray();

        internal static AreaAuthoringIssue Error(string code, string message, string assetPath = null, string contextId = null) =>
            new(AreaAuthoringIssueSeverity.Error, code, message, assetPath, contextId);
    }
}
