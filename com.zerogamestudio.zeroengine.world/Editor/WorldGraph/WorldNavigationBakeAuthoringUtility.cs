using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldNavigationBakeAuthoringUtility
    {
        private const string DefaultPrefix = "NavMesh_";

        public static NavMeshData EnsurePlanarNavigationDataAsset(WorldCellDefinition cell, string assetFolder, Bounds cellLocalBounds, bool forceRebuild = false, string assetNamePrefix = DefaultPrefix)
        {
            if (cell == null || string.IsNullOrWhiteSpace(cell.CellId) || string.IsNullOrWhiteSpace(assetFolder)) return null;
            WorldAuthoringAssetUtility.EnsureFolder(assetFolder);
            var path = GetNavigationDataAssetPath(assetFolder, cell.CellId, assetNamePrefix);
            var existing = AssetDatabase.LoadAssetAtPath<NavMeshData>(path);
            if (existing != null && !forceRebuild) return existing;

            var fresh = BuildPlanarNavigationData(cellLocalBounds);
            if (fresh == null) { Debug.LogWarning($"[WorldNavigationBakeAuthoringUtility] Failed to bake navigation data for {cell.CellId}."); return forceRebuild ? null : existing; }
            fresh.name = $"{assetNamePrefix}{WorldAuthoringAssetUtility.SanitizeId(cell.CellId)}";
            if (existing != null) { EditorUtility.CopySerialized(fresh, existing); existing.name = fresh.name; EditorUtility.SetDirty(existing); Object.DestroyImmediate(fresh); return existing; }
            AssetDatabase.CreateAsset(fresh, path);
            return fresh;
        }

        public static Bounds CreateBoundsFromAnchors(WorldCellDefinition cell, float padding = 2f, float minimumSize = 4f)
        {
            if (cell == null) return new(Vector3.zero, new(minimumSize, minimumSize, minimumSize));
            bool has = false; Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (var a in cell.Anchors)
            {
                if (a == null) continue;
                if (!has) { min = max = a.CellLocalPosition; has = true; }
                else { min = Vector3.Min(min, a.CellLocalPosition); max = Vector3.Max(max, a.CellLocalPosition); }
            }
            if (!has) return new(Vector3.zero, new(minimumSize, minimumSize, minimumSize));
            var sz = max - min;
            return new((min + max) * 0.5f, new(Mathf.Max(sz.x + padding * 2f, minimumSize), minimumSize, Mathf.Max(sz.z + padding * 2f, minimumSize)));
        }

        public static string GetNavigationDataAssetPath(string assetFolder, string cellId, string assetNamePrefix = DefaultPrefix) =>
            $"{assetFolder}/{assetNamePrefix}{WorldAuthoringAssetUtility.SanitizeId(cellId)}.asset";

        public static NavMeshData BuildPlanarNavigationData(Bounds cellLocalBounds)
        {
            var settings = NavMesh.GetSettingsByID(0);
            if (settings.agentTypeID == -1) { settings.agentTypeID = 0; settings.agentRadius = 0.5f; settings.agentHeight = 2f; settings.agentSlope = 45f; settings.agentClimb = 0.4f; }
            var src = new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box, area = 0,
                transform = Matrix4x4.TRS(new(cellLocalBounds.center.x, cellLocalBounds.center.y - 0.05f, cellLocalBounds.center.z), Quaternion.identity, Vector3.one),
                size = new(cellLocalBounds.size.x, 0.1f, cellLocalBounds.size.z)
            };
            return NavMeshBuilder.BuildNavMeshData(settings, new List<NavMeshBuildSource> { src }, cellLocalBounds, Vector3.zero, Quaternion.identity);
        }
    }
}
