using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using ZeroEngine.World.Authoring;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldSceneContractValidator
    {
        private static readonly WorldCellLayer[] Layers =
        {
            WorldCellLayer.Geometry, WorldCellLayer.Collision, WorldCellLayer.Navigation,
            WorldCellLayer.GameplayMarkers, WorldCellLayer.LightingAndVolumes, WorldCellLayer.Audio
        };

        public static IReadOnlyList<AreaAuthoringIssue> Validate(WorldGraphGraduationProfile profile)
        {
            if (profile?.Graph == null || profile.GetCellScenePath == null) return Array.Empty<AreaAuthoringIssue>();
            var issues = new List<AreaAuthoringIssue>();
            foreach (var cell in profile.Graph.EnumerateCells()) ValidateCell(profile, cell, issues);
            return issues;
        }

        private static void ValidateCell(WorldGraphGraduationProfile p, WorldCellDefinition cell, ICollection<AreaAuthoringIssue> issues)
        {
            var path = p.GetCellScenePath(cell);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            { issues.Add(WorldGraphGraduationRunner.Error("WORLD_SCENE_MISSING", $"World cell scene is missing for {cell.CellId}: {path}.", path, cell.CellId)); return; }
            if (string.IsNullOrWhiteSpace(AssetDatabase.AssetPathToGUID(path)))
                issues.Add(WorldGraphGraduationRunner.Error("WORLD_SCENE_GUID_MISSING", $"World cell scene is not imported: {path}.", path, cell.CellId));

            var text = File.ReadAllText(path).Replace("\r\n", "\n");
            NeedObj(text, p.GetWorldCellRootName?.Invoke(cell.CellId), "WORLD_SCENE_ROOT_MISSING", "World cell root is missing.", path, cell.CellId, issues);
            ValidateLayers(p, cell, text, path, issues);
            ValidateAnchorsAndLinks(p, cell, text, path, issues);
            ValidateGeometry(p, cell.CellId, text, path, issues);
        }

        private static void ValidateLayers(WorldGraphGraduationProfile p, WorldCellDefinition cell, string text, string path, ICollection<AreaAuthoringIssue> issues)
        {
            foreach (var layer in Layers)
            {
                if ((cell.Layers & layer) == WorldCellLayer.None) continue;
                NeedObj(text, p.GetLayerRootName?.Invoke(layer), "WORLD_SCENE_LAYER_ROOT_MISSING", $"World cell layer root is missing for {layer}.", path, cell.CellId, issues);
                NeedObj(text, p.GetLayerReadinessMarkerName?.Invoke(layer), "WORLD_SCENE_LAYER_READINESS_MARKER_MISSING", $"World cell layer readiness marker is missing for {layer}.", path, cell.CellId, issues);
            }
        }

        private static void ValidateAnchorsAndLinks(WorldGraphGraduationProfile p, WorldCellDefinition cell, string text, string path, ICollection<AreaAuthoringIssue> issues)
        {
            var anchors = new HashSet<string>(cell.Anchors.Where(a => a != null).Select(a => a.AnchorId));
            foreach (var a in cell.Anchors.Where(a => a != null))
                NeedObj(text, "Anchor_" + a.AnchorId, "WORLD_SCENE_ANCHOR_MISSING", $"World cell scene anchor is missing: {a.AnchorId}.", path, a.AnchorId, issues);
            foreach (var link in p.Graph.TravelLinks.Where(l => l != null))
                ValidateLinkObjects(p, cell, anchors, link, text, path, issues);
        }

        private static void ValidateLinkObjects(WorldGraphGraduationProfile p, WorldCellDefinition cell, HashSet<string> anchors,
            WorldTravelLinkDefinition link, string text, string path, ICollection<AreaAuthoringIssue> issues)
        {
            bool hasGate = p.GetSeamlessInteriorGateName != null;
            if (p.GetTravelPortalName != null && (link.TravelMode == WorldTravelMode.PortalTransition || (link.TravelMode == WorldTravelMode.SeamlessInterior && !hasGate)))
            {
                if (anchors.Contains(link.FromAnchorId)) NeedObj(text, p.GetTravelPortalName(link.LinkId, link.FromAnchorId), "WORLD_SCENE_TRAVEL_PORTAL_MISSING", $"World cell scene travel portal is missing for link {link.LinkId}.", path, link.LinkId, issues);
                if (link.Bidirectional && anchors.Contains(link.ToAnchorId)) NeedObj(text, p.GetTravelPortalName(link.LinkId, link.ToAnchorId), "WORLD_SCENE_TRAVEL_PORTAL_MISSING", $"World cell scene travel portal is missing for bidirectional link {link.LinkId}.", path, link.LinkId, issues);
            }
            if (hasGate && link.TravelMode == WorldTravelMode.SeamlessInterior)
            {
                CheckGate(p, cell, anchors, link, link.FromAnchorId, link.ToAnchorId, text, path, issues);
                if (link.Bidirectional) CheckGate(p, cell, anchors, link, link.ToAnchorId, link.FromAnchorId, text, path, issues);
            }
            if (p.GetStreamingBoundaryName != null && link.TravelMode == WorldTravelMode.SeamlessWalk)
            {
                CheckBoundary(p, cell, anchors, link.FromAnchorId, link.ToAnchorId, text, path, issues);
                if (link.Bidirectional) CheckBoundary(p, cell, anchors, link.ToAnchorId, link.FromAnchorId, text, path, issues);
            }
        }

        private static void CheckGate(WorldGraphGraduationProfile p, WorldCellDefinition cell, HashSet<string> anchors,
            WorldTravelLinkDefinition link, string srcA, string dstA, string text, string path, ICollection<AreaAuthoringIssue> issues)
        {
            if (!anchors.Contains(srcA)) return;
            var target = p.Graph.FindCellContainingAnchor(dstA);
            var bnd = target == null ? null : cell.StreamingBoundaries.FirstOrDefault(b => b != null && b.TargetCellIds.Contains(target.CellId));
            if (bnd == null) { issues.Add(WorldGraphGraduationRunner.Error("WORLD_SCENE_SEAMLESS_INTERIOR_BOUNDARY_MISSING", $"World cell scene cannot resolve a seamless interior boundary for link {link.LinkId}.", path, link.LinkId)); return; }
            NeedObj(text, p.GetSeamlessInteriorGateName(bnd.BoundaryId, srcA), "WORLD_SCENE_SEAMLESS_INTERIOR_GATE_MISSING", $"World cell scene seamless interior gate is missing for link {link.LinkId}.", path, link.LinkId, issues);
        }

        private static void CheckBoundary(WorldGraphGraduationProfile p, WorldCellDefinition cell, HashSet<string> anchors,
            string srcA, string dstA, string text, string path, ICollection<AreaAuthoringIssue> issues)
        {
            if (!anchors.Contains(srcA)) return;
            var target = p.Graph.FindCellContainingAnchor(dstA);
            var bnd = target == null ? null : cell.StreamingBoundaries.FirstOrDefault(b => b != null && b.TargetCellIds.Contains(target.CellId));
            if (bnd != null) NeedObj(text, p.GetStreamingBoundaryName(bnd.BoundaryId, srcA), "WORLD_SCENE_STREAMING_BOUNDARY_MISSING", $"World cell scene streaming boundary is missing for {bnd.BoundaryId}.", path, bnd.BoundaryId, issues);
        }

        private static void ValidateGeometry(WorldGraphGraduationProfile p, string cellId, string text, string path, ICollection<AreaAuthoringIssue> issues)
        {
            if (string.IsNullOrWhiteSpace(p.GeometryContentObjectName)) return;
            if (TryFindNamedGoFileId(text, p.GeometryContentObjectName, out var goId)
                && HasComponent(text, "MeshFilter:", goId, false) && HasComponent(text, "MeshRenderer:", goId, true)) return;
            issues.Add(WorldGraphGraduationRunner.Error("WORLD_SCENE_GEOMETRY_CONTENT_INVALID",
                $"World cell scene must include {p.GeometryContentObjectName} with MeshFilter and enabled MeshRenderer.", path, cellId));
        }

        private static void NeedObj(string text, string name, string code, string msg, string path, string ctx, ICollection<AreaAuthoringIssue> issues)
        {
            if (!string.IsNullOrWhiteSpace(name) && !GetNameMarkers(name).Any(text.Contains))
                issues.Add(WorldGraphGraduationRunner.Error(code, $"{msg} Expected object name: {name}.", path, ctx));
        }

        private static IEnumerable<string> GetNameMarkers(string name)
        {
            yield return "m_Name: " + name + "\n";
            yield return "m_Name: '" + name.Replace("'", "''") + "'\n";
            yield return "m_Name: \"" + name.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"\n";
        }

        private static bool TryFindNamedGoFileId(string text, string name, out string fileId)
        {
            fileId = string.Empty;
            foreach (var marker in GetNameMarkers(name))
            {
                for (int idx = text.IndexOf(marker, StringComparison.Ordinal); idx >= 0; idx = text.IndexOf(marker, idx + marker.Length, StringComparison.Ordinal))
                {
                    var block = SliceYamlBlock(text, idx, marker.Length);
                    if (!block.Contains("GameObject:")) continue;
                    int nl = block.IndexOf('\n');
                    var hdr = nl < 0 ? block : block[..nl];
                    int amp = hdr.LastIndexOf('&');
                    if (amp >= 0 && amp < hdr.Length - 1 && !string.IsNullOrWhiteSpace(fileId = hdr[(amp + 1)..].Trim())) return true;
                }
            }
            return false;
        }

        private static bool HasComponent(string text, string header, string goFileId, bool requireEnabled)
        {
            for (int idx = text.IndexOf(header, StringComparison.Ordinal); idx >= 0; idx = text.IndexOf(header, idx + header.Length, StringComparison.Ordinal))
            {
                var block = SliceYamlBlock(text, idx, header.Length);
                if (block.Contains("m_GameObject: {fileID: " + goFileId) && (!requireEnabled || block.Contains("m_Enabled: 1"))) return true;
            }
            return false;
        }

        private static string SliceYamlBlock(string text, int idx, int len)
        {
            int start = text.LastIndexOf("\n--- !u!", idx, StringComparison.Ordinal);
            start = start < 0 ? 0 : start + 1;
            int end = text.IndexOf("\n--- !u!", idx + len, StringComparison.Ordinal);
            return text[start..(end < 0 ? text.Length : end)];
        }
    }
}
