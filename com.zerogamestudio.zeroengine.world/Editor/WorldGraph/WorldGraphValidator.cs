using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using ZeroEngine.World.Authoring;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldGraphValidator
    {
        private const float MinForwardSqrMag = 0.0001f;

        private sealed class Context
        {
            public readonly List<AreaAuthoringIssue> Issues = new();
            public readonly HashSet<string> RegionIds = new(), CellIds = new(), AnchorIds = new(), SceneAddrs = new(), BoundaryIds = new(), LinkIds = new(), NodeIds = new(), NodeAnchors = new();
            public readonly Dictionary<string, WorldAnchorKind> AnchorKinds = new();
            public readonly Dictionary<string, string> AnchorCells = new();
            public readonly Dictionary<string, WorldCellKind> CellKinds = new();

            public void Err(string code, string msg, string ctx = null) =>
                Issues.Add(new(AreaAuthoringIssueSeverity.Error, code, msg, null, ctx));

            public void Unique(string id, HashSet<string> set, string emptyCode, string dupCode, string label)
            {
                if (string.IsNullOrWhiteSpace(id)) { Err(emptyCode, $"{label} must not be empty."); return; }
                if (!IsStableId(id)) { Err(FormatCode(emptyCode), $"{label} '{id}' must use stable lowercase id characters.", id); return; }
                if (!set.Add(id)) Err(dupCode, $"Duplicate {label.ToLowerInvariant()} '{id}'.", id);
            }

            private static string FormatCode(string emptyCode) =>
                emptyCode.EndsWith("_EMPTY", StringComparison.Ordinal) ? emptyCode[..^6] + "_INVALID_FORMAT" : emptyCode + "_INVALID_FORMAT";
        }

        public static IReadOnlyList<AreaAuthoringIssue> Validate(WorldGraphSO graph, WorldGraphValidationOptions options)
        {
            var c = new Context();
            if (graph == null) { c.Err("WORLD_GRAPH_MISSING", "WorldGraph asset is missing."); return c.Issues; }
            if (string.IsNullOrWhiteSpace(graph.WorldGraphId)) c.Err("WORLD_GRAPH_ID_EMPTY", "WorldGraph must have a stable worldGraphId.");
            else if (!IsStableId(graph.WorldGraphId)) c.Err("WORLD_GRAPH_ID_INVALID_FORMAT", $"WorldGraph id '{graph.WorldGraphId}' must use stable lowercase id characters.");

            ValidateRegions(graph, options, c);
            ValidateBoundaries(graph, c);
            ValidateTravelLinks(graph, c);
            if (options.RequireInteriorReturnLinks) ValidateInteriorReturns(graph, c);
            ValidateFastTravelNodes(graph, c);
            return c.Issues;
        }

        private static void ValidateRegions(WorldGraphSO graph, WorldGraphValidationOptions options, Context c)
        {
            foreach (var region in graph.Regions)
            {
                if (region == null) { c.Err("WORLD_REGION_NULL", "WorldGraph contains a null region."); continue; }
                c.Unique(region.RegionId, c.RegionIds, "WORLD_REGION_ID_EMPTY", "WORLD_REGION_ID_DUPLICATE", "Region id");
                foreach (var cell in region.Cells) ValidateCell(region.RegionId, cell, options, c);
            }
        }

        private static void ValidateCell(string regionId, WorldCellDefinition cell, WorldGraphValidationOptions options, Context c)
        {
            if (cell == null) { c.Err("WORLD_CELL_NULL", $"Region '{regionId}' contains a null cell.", regionId); return; }
            c.Unique(cell.CellId, c.CellIds, "WORLD_CELL_ID_EMPTY", "WORLD_CELL_ID_DUPLICATE", "Cell id");
            if (!string.IsNullOrWhiteSpace(cell.CellId)) c.CellKinds.TryAdd(cell.CellId, cell.CellKind);
            if (!Enum.IsDefined(typeof(WorldCellKind), cell.CellKind)) c.Err("WORLD_CELL_KIND_INVALID", $"Cell '{cell.CellId}' has invalid cell kind '{cell.CellKind}'.", cell.CellId);
            if (!IsFinite(cell.WorldOrigin)) c.Err("WORLD_CELL_ORIGIN_INVALID", $"Cell '{cell.CellId}' has an invalid world origin {cell.WorldOrigin}.", cell.CellId);
            ValidateSceneAddress(cell, options, c);
            ValidateCellLayersAndBudget(cell, options, c);
            foreach (var anchor in cell.Anchors) ValidateAnchor(cell.CellId, anchor, c);
        }

        private static void ValidateSceneAddress(WorldCellDefinition cell, WorldGraphValidationOptions options, Context c)
        {
            if (!options.RequireSceneAddresses) return;
            if (string.IsNullOrWhiteSpace(cell.SceneAddress)) c.Err("WORLD_CELL_SCENE_ADDRESS_EMPTY", $"Cell '{cell.CellId}' must have a scene address.", cell.CellId);
            else if (!c.SceneAddrs.Add(cell.SceneAddress)) c.Err("WORLD_CELL_SCENE_ADDRESS_DUPLICATE", $"Duplicate world cell scene address '{cell.SceneAddress}'.", cell.SceneAddress);
        }

        private static void ValidateCellLayersAndBudget(WorldCellDefinition cell, WorldGraphValidationOptions options, Context c)
        {
            if (cell.Layers == WorldCellLayer.None) c.Err("WORLD_CELL_LAYERS_EMPTY", $"Cell '{cell.CellId}' must declare at least one load layer.", cell.CellId);
            else if ((cell.Layers & ~WorldCellLayer.All) != 0) c.Err("WORLD_CELL_LAYERS_INVALID", $"Cell '{cell.CellId}' has unsupported load layer bits '{cell.Layers}'.", cell.CellId);
            if (cell.BudgetWeight <= 0 || cell.BudgetWeight > options.MaxCellBudgetWeight) c.Err("WORLD_CELL_BUDGET_WEIGHT_INVALID", $"Cell '{cell.CellId}' has invalid budget weight {cell.BudgetWeight}.", cell.CellId);
        }

        private static void ValidateAnchor(string cellId, WorldAnchorDefinition a, Context c)
        {
            if (a == null) { c.Err("WORLD_ANCHOR_NULL", $"Cell '{cellId}' contains a null anchor.", cellId); return; }
            c.Unique(a.AnchorId, c.AnchorIds, "WORLD_ANCHOR_ID_EMPTY", "WORLD_ANCHOR_ID_DUPLICATE", "Anchor id");
            if (!Enum.IsDefined(typeof(WorldAnchorKind), a.AnchorKind)) c.Err("WORLD_ANCHOR_KIND_INVALID", $"Anchor '{a.AnchorId}' has invalid anchor kind '{a.AnchorKind}'.", a.AnchorId);
            if (!IsFinite(a.CellLocalPosition)) c.Err("WORLD_ANCHOR_POSITION_INVALID", $"Anchor '{a.AnchorId}' has an invalid local position {a.CellLocalPosition}.", a.AnchorId);
            if (!IsFinite(a.CellLocalForward) || a.CellLocalForward.sqrMagnitude < MinForwardSqrMag) c.Err("WORLD_ANCHOR_FORWARD_INVALID", $"Anchor '{a.AnchorId}' must have a finite non-zero local forward vector.", a.AnchorId);
            if (!string.IsNullOrWhiteSpace(a.AnchorId)) { c.AnchorKinds[a.AnchorId] = a.AnchorKind; c.AnchorCells.TryAdd(a.AnchorId, cellId); }
        }

        private static void ValidateBoundaries(WorldGraphSO graph, Context c)
        {
            foreach (var cell in graph.EnumerateCells())
            {
                var targetMap = new Dictionary<string, string>();
                foreach (var b in cell.StreamingBoundaries) ValidateBoundary(cell.CellId, b, targetMap, c);
            }
        }

        private static void ValidateBoundary(string cellId, WorldStreamingBoundaryDefinition b, Dictionary<string, string> targetMap, Context c)
        {
            if (b == null) { c.Err("WORLD_STREAMING_BOUNDARY_NULL", $"Cell '{cellId}' contains a null streaming boundary.", cellId); return; }
            c.Unique(b.BoundaryId, c.BoundaryIds, "WORLD_STREAMING_BOUNDARY_ID_EMPTY", "WORLD_STREAMING_BOUNDARY_ID_DUPLICATE", "Streaming boundary id");
            if (b.TargetCellIds == null || b.TargetCellIds.Count == 0) { c.Err("WORLD_STREAMING_BOUNDARY_TARGETS_EMPTY", $"Streaming boundary '{b.BoundaryId}' must reference at least one target cell.", cellId); return; }
            var seenTargets = new HashSet<string>();
            foreach (var tid in b.TargetCellIds) ValidateBoundaryTarget(cellId, b.BoundaryId, tid, seenTargets, targetMap, c);
        }

        private static void ValidateBoundaryTarget(string cellId, string boundaryId, string tid, HashSet<string> seen, Dictionary<string, string> targetMap, Context c)
        {
            if (string.IsNullOrWhiteSpace(tid)) { c.Err("WORLD_STREAMING_BOUNDARY_TARGET_EMPTY", $"Streaming boundary '{boundaryId}' contains an empty target cell id.", cellId); return; }
            if (!seen.Add(tid)) c.Err("WORLD_STREAMING_BOUNDARY_TARGET_DUPLICATE", $"Streaming boundary '{boundaryId}' references target cell '{tid}' more than once.", cellId);
            else if (targetMap.TryGetValue(tid, out var existing)) c.Err("WORLD_STREAMING_BOUNDARY_TARGET_CELL_DUPLICATE", $"Cell '{cellId}' has multiple streaming boundaries targeting cell '{tid}' ('{existing}' and '{boundaryId}').", cellId);
            else targetMap[tid] = boundaryId;
            if (tid == cellId) c.Err("WORLD_STREAMING_BOUNDARY_TARGET_SELF", $"Streaming boundary '{boundaryId}' cannot target its own source cell '{cellId}'.", cellId);
            if (!c.CellIds.Contains(tid)) c.Err("WORLD_STREAMING_BOUNDARY_TARGET_MISSING", $"Streaming boundary '{boundaryId}' references missing cell '{tid}'.", cellId);
        }

        private static void ValidateTravelLinks(WorldGraphSO graph, Context c)
        {
            foreach (var link in graph.TravelLinks) ValidateTravelLink(link, c);
        }

        private static void ValidateTravelLink(WorldTravelLinkDefinition link, Context c)
        {
            if (link == null) { c.Err("WORLD_TRAVEL_LINK_NULL", "WorldGraph contains a null travel link."); return; }
            c.Unique(link.LinkId, c.LinkIds, "WORLD_TRAVEL_LINK_ID_EMPTY", "WORLD_TRAVEL_LINK_ID_DUPLICATE", "Travel link id");
            if (!Enum.IsDefined(typeof(WorldTravelMode), link.TravelMode)) c.Err("WORLD_TRAVEL_LINK_MODE_INVALID", $"Travel link '{link.LinkId}' has invalid travel mode '{link.TravelMode}'.", link.LinkId);
            if (!string.IsNullOrWhiteSpace(link.FromAnchorId) && link.FromAnchorId == link.ToAnchorId) c.Err("WORLD_TRAVEL_LINK_SELF_ANCHOR", $"Travel link '{link.LinkId}' cannot start and end at the same anchor '{link.FromAnchorId}'.", link.LinkId);
            if (c.AnchorCells.TryGetValue(link.FromAnchorId, out var fc) && c.AnchorCells.TryGetValue(link.ToAnchorId, out var tc) && fc == tc) c.Err("WORLD_TRAVEL_LINK_SAME_CELL", $"Travel link '{link.LinkId}' cannot connect anchors inside the same cell '{fc}'.", link.LinkId);
            CheckAnchorKind(link, link.FromAnchorId, c); CheckAnchorKind(link, link.ToAnchorId, c);
            if (!c.AnchorIds.Contains(link.FromAnchorId)) c.Err("WORLD_TRAVEL_LINK_ANCHOR_MISSING", $"Travel link '{link.LinkId}' references missing from anchor '{link.FromAnchorId}'.", link.LinkId);
            if (!c.AnchorIds.Contains(link.ToAnchorId)) c.Err("WORLD_TRAVEL_LINK_ANCHOR_MISSING", $"Travel link '{link.LinkId}' references missing to anchor '{link.ToAnchorId}'.", link.LinkId);
        }

        private static void CheckAnchorKind(WorldTravelLinkDefinition link, string anchorId, Context c)
        {
            if (!c.AnchorKinds.TryGetValue(anchorId, out var kind)) return;
            bool ok = link.TravelMode switch
            {
                WorldTravelMode.SeamlessWalk => kind == WorldAnchorKind.RoadExit,
                WorldTravelMode.SeamlessInterior => kind is WorldAnchorKind.InteriorEntry or WorldAnchorKind.InteriorExit,
                WorldTravelMode.PortalTransition => kind is WorldAnchorKind.Portal or WorldAnchorKind.RoadExit,
                WorldTravelMode.FastTravel => kind is WorldAnchorKind.FastTravel or WorldAnchorKind.BattleReturn,
                _ => true
            };
            if (!ok) c.Err("WORLD_TRAVEL_LINK_ANCHOR_KIND_MISMATCH", $"Travel link '{link.LinkId}' uses {link.TravelMode} but anchor '{anchorId}' is {kind}.", link.LinkId);
        }

        private static void ValidateInteriorReturns(WorldGraphSO graph, Context c)
        {
            var links = graph.TravelLinks.Where(l => l != null && l.TravelMode == WorldTravelMode.SeamlessInterior).ToArray();
            foreach (var ic in graph.EnumerateCells().Where(cell => cell.CellKind == WorldCellKind.Interior))
            {
                if (!ic.Anchors.Any(a => a != null && a.AnchorKind == WorldAnchorKind.InteriorExit && LinksToExterior(a.AnchorId, links, c)))
                    c.Err("WORLD_INTERIOR_RETURN_LINK_MISSING", $"Interior cell '{ic.CellId}' must have an InteriorExit anchor linked back to an exterior anchor.", ic.CellId);
            }
        }

        private static bool LinksToExterior(string anchorId, WorldTravelLinkDefinition[] links, Context c) =>
            links.Any(l =>
            {
                string other = l.FromAnchorId == anchorId ? l.ToAnchorId : l.ToAnchorId == anchorId ? l.FromAnchorId : null;
                return !string.IsNullOrWhiteSpace(other) && c.AnchorCells.TryGetValue(other, out var oc) && c.CellKinds.TryGetValue(oc, out var ok) && ok != WorldCellKind.Interior;
            });

        private static void ValidateFastTravelNodes(WorldGraphSO graph, Context c)
        {
            foreach (var n in graph.FastTravelNodes) ValidateFastTravelNode(n, c);
            foreach (var link in graph.TravelLinks.Where(l => l != null && l.TravelMode == WorldTravelMode.FastTravel))
            {
                if (!c.NodeAnchors.Contains(link.ToAnchorId)) c.Err("WORLD_FAST_TRAVEL_LINK_NODE_MISSING", $"Fast travel link '{link.LinkId}' must target a registered fast travel node anchor '{link.ToAnchorId}'.", link.LinkId);
                if (link.Bidirectional && !c.NodeAnchors.Contains(link.FromAnchorId)) c.Err("WORLD_FAST_TRAVEL_LINK_NODE_MISSING", $"Bidirectional fast travel link '{link.LinkId}' must start from a registered fast travel node anchor '{link.FromAnchorId}'.", link.LinkId);
            }
        }

        private static void ValidateFastTravelNode(WorldFastTravelNodeDefinition n, Context c)
        {
            if (n == null) { c.Err("WORLD_FAST_TRAVEL_NODE_NULL", "WorldGraph contains a null fast travel node."); return; }
            c.Unique(n.NodeId, c.NodeIds, "WORLD_FAST_TRAVEL_NODE_ID_EMPTY", "WORLD_FAST_TRAVEL_NODE_ID_DUPLICATE", "Fast travel node id");
            if (!string.IsNullOrWhiteSpace(n.AnchorId) && !c.NodeAnchors.Add(n.AnchorId)) c.Err("WORLD_FAST_TRAVEL_NODE_ANCHOR_DUPLICATE", $"Fast travel anchor '{n.AnchorId}' is registered by more than one node.", n.AnchorId);
            if (!c.AnchorIds.Contains(n.AnchorId)) c.Err("WORLD_FAST_TRAVEL_ANCHOR_MISSING", $"Fast travel node '{n.NodeId}' references missing anchor '{n.AnchorId}'.", n.NodeId);
            else if (c.AnchorKinds.TryGetValue(n.AnchorId, out var k) && k != WorldAnchorKind.FastTravel) c.Err("WORLD_FAST_TRAVEL_NODE_ANCHOR_KIND_INVALID", $"Fast travel node '{n.NodeId}' must reference a FastTravel anchor, but '{n.AnchorId}' is {k}.", n.NodeId);
            if (string.IsNullOrWhiteSpace(n.UnlockFactId)) c.Err("WORLD_FAST_TRAVEL_UNLOCK_EMPTY", $"Fast travel node '{n.NodeId}' must have an unlock fact id.", n.NodeId);
            else if (!IsStableId(n.UnlockFactId)) c.Err("WORLD_FAST_TRAVEL_UNLOCK_INVALID_FORMAT", $"Fast travel node '{n.NodeId}' has invalid unlock fact id '{n.UnlockFactId}'.", n.NodeId);
        }

        private static bool IsStableId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || !IsAlphaNum(id[0]) || !IsAlphaNum(id[^1])) return false;
            foreach (var ch in id) if (!IsAlphaNum(ch) && ch != '.' && ch != '_' && ch != '-') return false;
            return true;
        }

        private static bool IsAlphaNum(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        private static bool IsFinite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    }
}
