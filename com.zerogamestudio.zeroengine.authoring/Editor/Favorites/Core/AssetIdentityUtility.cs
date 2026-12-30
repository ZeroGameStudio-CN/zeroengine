using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using ZeroEngine.EditorUI;
using Object = UnityEngine.Object;

namespace ZeroEngine.Favorites.Editor
{
    public static class AssetIdentityUtility
    {
        public static bool TryCaptureFromObject(Object obj, out string guid, out long localFileId, out string assetPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind) =>
            TryCaptureFromObject(obj, out guid, out localFileId, out assetPath, out assetName, out typeName, out kind, out _);

        internal static bool TryCaptureFromObject(Object obj, out string guid, out long localFileId, out string assetPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind, out bool isMainAsset)
        {
            guid = assetPath = assetName = typeName = string.Empty; localFileId = 0; kind = FavoriteAssetKind.Other; isMainAsset = false;
            if (obj == null) return false;
            assetPath = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(assetPath)) return false;

            if (AssetDatabase.IsValidFolder(assetPath)) { guid = AssetDatabase.AssetPathToGUID(assetPath); isMainAsset = true; }
            else if (!AssetDatabase.Contains(obj) || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out guid, out localFileId)) return false;
            else isMainAsset = AssetDatabase.IsMainAsset(obj);
            if (string.IsNullOrEmpty(guid)) return false;

            kind = ClassifyAsset(obj, assetPath);
            assetName = GetAssetName(obj, assetPath, kind);
            typeName = obj.GetType().Name;
            return true;
        }

        public static bool TryCaptureFromPath(string assetPath, out string guid, out long localFileId, out string normalizedPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind) =>
            TryCaptureFromPath(assetPath, out guid, out localFileId, out normalizedPath, out assetName, out typeName, out kind, out _);

        internal static bool TryCaptureFromPath(string assetPath, out string guid, out long localFileId, out string normalizedPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind, out bool isMainAsset)
        {
            string p = assetPath?.Trim().Replace('\\', '/').TrimEnd('/');
            Object asset = string.IsNullOrEmpty(p) ? null : AssetDatabase.IsValidFolder(p) ? AssetDatabase.LoadAssetAtPath<DefaultAsset>(p) : AssetDatabase.LoadMainAssetAtPath(p);
            return TryCaptureFromObject(asset, out guid, out localFileId, out normalizedPath, out assetName, out typeName, out kind, out isMainAsset);
        }

        public static bool TryResolveAsset(string guid, long localFileId, out string currentPath, out Object asset, out bool subAssetMissing)
        {
            asset = null; subAssetMissing = false;
            currentPath = string.IsNullOrWhiteSpace(guid) ? string.Empty : AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(currentPath)) return false;

            if (AssetDatabase.IsValidFolder(currentPath))
            {
                if (localFileId != 0) { subAssetMissing = true; return false; }
                return (asset = AssetDatabase.LoadAssetAtPath<DefaultAsset>(currentPath)) != null;
            }

            var main = AssetDatabase.LoadMainAssetAtPath(currentPath);
            if (main == null) return false;
            if (localFileId == 0 || HasIdentity(main, guid, localFileId)) { asset = main; return true; }
            foreach (var c in AssetDatabase.LoadAllAssetsAtPath(currentPath))
                if (HasIdentity(c, guid, localFileId)) { asset = c; return true; }
            subAssetMissing = true;
            return false;
        }

        private static bool HasIdentity(Object asset, string guid, long localFileId) =>
            asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string g, out long id) &&
            id == localFileId && string.Equals(g, guid, StringComparison.OrdinalIgnoreCase);

        public static ResolvedFavoriteAsset Resolve(FavoriteEntry entry)
        {
            if (entry == null) return new(null, FavoriteItemStatus.Missing, null, null, null, null, FavoriteAssetKind.Other);
            if (!TryResolveAsset(entry.guid, entry.localFileId, out string path, out var asset, out bool subMissing))
                return new(entry, subMissing ? FavoriteItemStatus.SubAssetMissing : FavoriteItemStatus.Missing, entry.lastKnownPath, null, entry.lastKnownName, entry.assetTypeName, entry.kind);
            var kind = ClassifyAsset(asset, path);
            return new(entry, FavoriteItemStatus.Available, path, asset, GetAssetName(asset, path, kind), asset.GetType().Name, kind);
        }

        private static string GetAssetName(Object asset, string path, FavoriteAssetKind kind) =>
            !string.IsNullOrEmpty(asset.name) ? asset.name : kind == FavoriteAssetKind.Folder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);

        public static FavoriteAssetKind ClassifyAsset(Object asset, string assetPath)
        {
            if (!string.IsNullOrEmpty(assetPath) && AssetDatabase.IsValidFolder(assetPath)) return FavoriteAssetKind.Folder;
            string ext = Path.GetExtension(assetPath);
            if (string.Equals(ext, ".prefab", StringComparison.OrdinalIgnoreCase) || (asset is GameObject && PrefabUtility.GetPrefabAssetType(asset) != PrefabAssetType.NotAPrefab)) return FavoriteAssetKind.Prefab;
            if (asset is SceneAsset || string.Equals(ext, ".unity", StringComparison.OrdinalIgnoreCase)) return FavoriteAssetKind.Scene;
            if (asset is MonoScript || string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase)) return FavoriteAssetKind.Script;
            return asset switch { ScriptableObject => FavoriteAssetKind.ScriptableObject, Material => FavoriteAssetKind.Material, AudioClip => FavoriteAssetKind.Audio, Texture or Sprite => FavoriteAssetKind.Texture, _ => FavoriteAssetKind.Other };
        }

        public static string GetKindDisplayLabel(FavoriteAssetKind kind) => kind switch
        {
            FavoriteAssetKind.Prefab => "Prefab", FavoriteAssetKind.ScriptableObject => "配置", FavoriteAssetKind.Scene => "场景",
            FavoriteAssetKind.Material => "材质", FavoriteAssetKind.Folder => "文件夹", FavoriteAssetKind.Script => "脚本",
            FavoriteAssetKind.Audio => "音频", FavoriteAssetKind.Texture => "贴图", _ => "资产"
        };

        public static string GetPrimaryActionLabel(ResolvedFavoriteAsset r) => !r.IsAvailable ? "暂不可用" : r.Kind switch
        {
            FavoriteAssetKind.Prefab => "编辑", FavoriteAssetKind.Scene => "打开场景", FavoriteAssetKind.Folder => "定位",
            _ when DataToolkitBridge.CanOpenInDataToolkit(r.Asset) => "数据表", FavoriteAssetKind.Script => "打开", _ => "选中"
        };

        public static bool ExecutePrimaryAction(ResolvedFavoriteAsset r, IEditorWorkspaceRouteNavigator routeNavigator = null)
        {
            if (!r.IsAvailable) return false;
            switch (r.Kind)
            {
                case FavoriteAssetKind.Scene:
                    if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return false;
                    EditorSceneManager.OpenScene(r.CurrentPath, OpenSceneMode.Single); return true;
                case FavoriteAssetKind.Prefab:
                case FavoriteAssetKind.Script:
                    return AssetDatabase.OpenAsset(r.Asset);
                case FavoriteAssetKind.ScriptableObject:
                    if (DataToolkitBridge.TryOpenInDataToolkit(r.Asset, routeNavigator)) return true;
                    break;
            }
            Selection.activeObject = r.Asset;
            return PingAsset(r);
        }

        public static bool PingAsset(ResolvedFavoriteAsset r) { if (!r.IsAvailable) return false; EditorGUIUtility.PingObject(r.Asset); return true; }

        public static bool MatchesQuery(FavoriteEntry entry, ResolvedFavoriteAsset resolved, string query, FavoriteAssetKind? kindFilter, IReadOnlyList<string> groupNames = null)
        {
            if (kindFilter.HasValue && resolved.Kind != kindFilter.Value) return false;
            if (string.IsNullOrWhiteSpace(query)) return true;
            foreach (string t in query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                if (!Has(entry?.alias, t) && !Has(resolved.OriginalName, t) && !Has(resolved.CurrentPath, t) && !Has(entry?.lastKnownPath, t) &&
                    !Has(resolved.TypeLabel, t) && !Has(entry?.assetTypeName, t) && !Has(entry?.note, t) && !MatchesGroup(groupNames, t))
                    return false;
            return true;
        }

        private static bool MatchesGroup(IReadOnlyList<string> names, string t) { if (names == null) return false; for (int i = 0; i < names.Count; i++) if (Has(names[i], t)) return true; return false; }
        private static bool Has(string v, string t) => v != null && v.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0;

        public static string FormatRelativeTime(long utcTicks, DateTime? utcNowOverride = null)
        {
            var now = utcNowOverride ?? DateTime.UtcNow;
            if (utcTicks <= 0 || utcTicks >= now.Ticks) return "刚刚";
            var time = new DateTime(utcTicks, DateTimeKind.Utc);
            var age = now - time;
            if (age.TotalMinutes < 1) return "刚刚";
            if (age.TotalHours < 1) return $"{age.Minutes} 分钟前";
            if (age.TotalDays < 1) return $"{age.Hours} 小时前";
            if (age.Days == 1) return "昨天";
            return age.Days < 7 ? $"{age.Days} 天前" : time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
