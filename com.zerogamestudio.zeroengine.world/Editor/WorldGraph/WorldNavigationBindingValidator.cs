using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine.AI;
using ZeroEngine.World.Authoring;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldNavigationBindingValidator
    {
        public static IReadOnlyList<AreaAuthoringIssue> Validate(WorldGraphGraduationProfile profile)
        {
            if (profile?.Graph == null || profile.GetNavigationAssetPath == null) return Array.Empty<AreaAuthoringIssue>();
            var issues = new List<AreaAuthoringIssue>();
            foreach (var cell in profile.Graph.EnumerateCells())
            {
                var navPath = profile.GetNavigationAssetPath(cell);
                if (AssetDatabase.LoadAssetAtPath<NavMeshData>(navPath) == null)
                { issues.Add(WorldGraphGraduationRunner.Error("WORLD_NAVIGATION_ASSET_MISSING", $"Baked NavMeshData is missing for {cell.CellId}: {navPath}.", navPath, cell.CellId)); continue; }
                if (!profile.RequireStrictNavigationSceneBinding || profile.GetCellScenePath == null) continue;

                var scenePath = profile.GetCellScenePath(cell);
                if (string.IsNullOrWhiteSpace(scenePath) || !File.Exists(scenePath))
                { issues.Add(WorldGraphGraduationRunner.Error("WORLD_NAVIGATION_SCENE_MISSING", $"World cell scene is missing for navigation binding validation: {scenePath}.", scenePath, cell.CellId)); continue; }
                var navGuid = AssetDatabase.AssetPathToGUID(navPath);
                if (string.IsNullOrWhiteSpace(navGuid))
                { issues.Add(WorldGraphGraduationRunner.Error("WORLD_NAVIGATION_ASSET_GUID_MISSING", $"Baked NavMeshData guid is missing for {cell.CellId}: {navPath}.", navPath, cell.CellId)); continue; }

                bool bound = AreaAuthoringYamlScanner.ExtractComponentBlocks(File.ReadAllText(scenePath), profile.NavigationReadinessSourceScriptGuid)
                    .Any(b => b.Contains("m_Enabled: 1") && b.Contains("_sourceId: " + profile.NavigationSourceId)
                        && b.Contains("_requiresBakedNavMeshData: 1")
                        && b.Source.Replace("\r\n", "\n").Split('\n').Any(l =>
                        {
                            var t = l.TrimStart();
                            return t.StartsWith("_navMeshData:", StringComparison.Ordinal) && t.Contains("_navMeshData: {fileID:", StringComparison.Ordinal) && t.Contains("guid: " + navGuid, StringComparison.Ordinal);
                        }));
                if (!bound)
                    issues.Add(WorldGraphGraduationRunner.Error("WORLD_NAVIGATION_SCENE_BINDING_MISSING", $"World cell scene must bind baked NavMeshData {navPath}.", scenePath, cell.CellId));
            }
            return issues;
        }
    }
}
