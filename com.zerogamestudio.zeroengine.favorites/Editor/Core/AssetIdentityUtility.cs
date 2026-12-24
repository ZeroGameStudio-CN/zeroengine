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
        public static bool TryCaptureFromObject(
            Object obj, out string guid, out long localFileId, out string assetPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind)
        {
            return TryCaptureFromObject(obj, out guid, out localFileId, out assetPath,
                out assetName, out typeName, out kind, out _);
        }

        internal static bool TryCaptureFromObject(
            Object obj, out string guid, out long localFileId, out string assetPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind, out bool isMainAsset)
        {
            guid = assetPath = assetName = typeName = string.Empty;
            localFileId = 0;
            kind = FavoriteAssetKind.Other;
            isMainAsset = false;
            if (obj == null)
                return false;

            assetPath = AssetDatabase.GetAssetPath(obj);
            if (string.IsNullOrEmpty(assetPath))
                return false;

            if (AssetDatabase.IsValidFolder(assetPath))
            {
                guid = AssetDatabase.AssetPathToGUID(assetPath);
                isMainAsset = true;
            }
            else if (!AssetDatabase.Contains(obj) ||
                     !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out guid, out localFileId))
            {
                return false;
            }
            else
            {
                isMainAsset = AssetDatabase.IsMainAsset(obj);
            }

            if (string.IsNullOrEmpty(guid))
                return false;

            kind = ClassifyAsset(obj, assetPath);
            assetName = GetAssetName(obj, assetPath, kind);
            typeName = obj.GetType().Name;
            return true;
        }

        public static bool TryCaptureFromPath(
            string assetPath, out string guid, out long localFileId, out string normalizedPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind)
        {
            return TryCaptureFromPath(assetPath, out guid, out localFileId, out normalizedPath,
                out assetName, out typeName, out kind, out _);
        }

        internal static bool TryCaptureFromPath(
            string assetPath, out string guid, out long localFileId, out string normalizedPath,
            out string assetName, out string typeName, out FavoriteAssetKind kind, out bool isMainAsset)
        {
            string path = assetPath?.Trim().Replace('\\', '/').TrimEnd('/');
            Object asset = null;
            if (!string.IsNullOrEmpty(path))
            {
                asset = AssetDatabase.IsValidFolder(path)
                    ? AssetDatabase.LoadAssetAtPath<DefaultAsset>(path)
                    : AssetDatabase.LoadMainAssetAtPath(path);
            }

            return TryCaptureFromObject(asset, out guid, out localFileId, out normalizedPath,
                out assetName, out typeName, out kind, out isMainAsset);
        }

        public static bool TryResolveAsset(
            string guid, long localFileId, out string currentPath, out Object asset, out bool subAssetMissing)
        {
            asset = null;
            subAssetMissing = false;
            currentPath = string.IsNullOrWhiteSpace(guid) ? string.Empty : AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(currentPath))
                return false;

            if (AssetDatabase.IsValidFolder(currentPath))
            {
                // Folders have canonical localFileId == 0 and no sub-assets; refuse non-zero IDs
                // so Resolve and IsPathFavorited/IsAssetFavorited never disagree.
                if (localFileId != 0)
                {
                    subAssetMissing = true;
                    return false;
                }

                asset = AssetDatabase.LoadAssetAtPath<DefaultAsset>(currentPath);
                return asset != null;
            }

            var main = AssetDatabase.LoadMainAssetAtPath(currentPath);
            if (main == null)
                return false;

            if (localFileId == 0 || HasIdentity(main, guid, localFileId))
            {
                asset = main;
                return true;
            }

            // A missing sub-asset must never silently select the main asset or a sibling.
            foreach (var candidate in AssetDatabase.LoadAllAssetsAtPath(currentPath))
            {
                if (HasIdentity(candidate, guid, localFileId))
                {
                    asset = candidate;
                    return true;
                }
            }

            subAssetMissing = true;
            return false;
        }

        private static bool HasIdentity(Object asset, string guid, long localFileId)
        {
            return asset != null &&
                   AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string actualGuid, out long actualId) &&
                   actualId == localFileId && string.Equals(actualGuid, guid, StringComparison.OrdinalIgnoreCase);
        }

        public static ResolvedFavoriteAsset Resolve(FavoriteEntry entry)
        {
            if (entry == null)
                return new ResolvedFavoriteAsset(null, FavoriteItemStatus.Missing, null, null, null, null,
                    FavoriteAssetKind.Other);

            if (!TryResolveAsset(entry.guid, entry.localFileId, out string path, out var asset, out bool subMissing))
            {
                var status = subMissing ? FavoriteItemStatus.SubAssetMissing : FavoriteItemStatus.Missing;
                return new ResolvedFavoriteAsset(entry, status, entry.lastKnownPath, null,
                    entry.lastKnownName, entry.assetTypeName, entry.kind);
            }

            var kind = ClassifyAsset(asset, path);
            return new ResolvedFavoriteAsset(entry, FavoriteItemStatus.Available, path, asset,
                GetAssetName(asset, path, kind), asset.GetType().Name, kind);
        }

        private static string GetAssetName(Object asset, string path, FavoriteAssetKind kind)
        {
            if (!string.IsNullOrEmpty(asset.name))
                return asset.name;
            return kind == FavoriteAssetKind.Folder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        }

        public static FavoriteAssetKind ClassifyAsset(Object asset, string assetPath)
        {
            if (!string.IsNullOrEmpty(assetPath) && AssetDatabase.IsValidFolder(assetPath))
                return FavoriteAssetKind.Folder;
            string extension = Path.GetExtension(assetPath);
            if (string.Equals(extension, ".prefab", StringComparison.OrdinalIgnoreCase) ||
                (asset is GameObject && PrefabUtility.GetPrefabAssetType(asset) != PrefabAssetType.NotAPrefab))
                return FavoriteAssetKind.Prefab;
            if (asset is SceneAsset || string.Equals(extension, ".unity", StringComparison.OrdinalIgnoreCase))
                return FavoriteAssetKind.Scene;
            if (asset is MonoScript || string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase))
                return FavoriteAssetKind.Script;
            if (asset is ScriptableObject)
                return FavoriteAssetKind.ScriptableObject;
            if (asset is Material)
                return FavoriteAssetKind.Material;
            if (asset is AudioClip)
                return FavoriteAssetKind.Audio;
            if (asset is Texture || asset is Sprite)
                return FavoriteAssetKind.Texture;
            return FavoriteAssetKind.Other;
        }

        public static string GetKindDisplayLabel(FavoriteAssetKind kind)
        {
            return kind switch
            {
                FavoriteAssetKind.Prefab => "Prefab",
                FavoriteAssetKind.ScriptableObject => "配置",
                FavoriteAssetKind.Scene => "场景",
                FavoriteAssetKind.Material => "材质",
                FavoriteAssetKind.Folder => "文件夹",
                FavoriteAssetKind.Script => "脚本",
                FavoriteAssetKind.Audio => "音频",
                FavoriteAssetKind.Texture => "贴图",
                _ => "资产"
            };
        }

        public static string GetPrimaryActionLabel(ResolvedFavoriteAsset resolved)
        {
            if (!resolved.IsAvailable)
                return "暂不可用";
            return resolved.Kind switch
            {
                FavoriteAssetKind.Prefab => "编辑",
                FavoriteAssetKind.Scene => "打开场景",
                FavoriteAssetKind.Folder => "定位",
                _ when DataToolkitBridge.CanOpenInDataToolkit(resolved.Asset) => "数据表",
                FavoriteAssetKind.Script => "打开",
                _ => "选中"
            };
        }

        public static bool ExecutePrimaryAction(
            ResolvedFavoriteAsset resolved, IEditorWorkspaceRouteNavigator routeNavigator = null)
        {
            if (!resolved.IsAvailable)
                return false;

            switch (resolved.Kind)
            {
                case FavoriteAssetKind.Scene:
                    if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                        return false;
                    EditorSceneManager.OpenScene(resolved.CurrentPath, OpenSceneMode.Single);
                    return true;
                case FavoriteAssetKind.Prefab:
                case FavoriteAssetKind.Script:
                    return AssetDatabase.OpenAsset(resolved.Asset);
                case FavoriteAssetKind.ScriptableObject:
                    if (DataToolkitBridge.TryOpenInDataToolkit(resolved.Asset, routeNavigator))
                        return true;
                    break;
            }

            Selection.activeObject = resolved.Asset;
            return PingAsset(resolved);
        }

        public static bool PingAsset(ResolvedFavoriteAsset resolved)
        {
            if (!resolved.IsAvailable)
                return false;
            EditorGUIUtility.PingObject(resolved.Asset);
            return true;
        }

        public static bool MatchesQuery(
            FavoriteEntry entry, ResolvedFavoriteAsset resolved, string query,
            FavoriteAssetKind? kindFilter, IReadOnlyList<string> groupNames = null)
        {
            if (kindFilter.HasValue && resolved.Kind != kindFilter.Value)
                return false;
            if (string.IsNullOrWhiteSpace(query))
                return true;

            foreach (string token in query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Contains(entry?.alias, token) && !Contains(resolved.OriginalName, token) &&
                    !Contains(resolved.CurrentPath, token) && !Contains(entry?.lastKnownPath, token) &&
                    !Contains(resolved.TypeLabel, token) && !Contains(entry?.assetTypeName, token) &&
                    !Contains(entry?.note, token) && !MatchesGroup(groupNames, token))
                    return false;
            }
            return true;
        }

        private static bool MatchesGroup(IReadOnlyList<string> names, string token)
        {
            if (names == null)
                return false;
            for (int i = 0; i < names.Count; i++)
            {
                if (Contains(names[i], token))
                    return true;
            }
            return false;
        }

        private static bool Contains(string value, string token)
        {
            return value != null && value.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string FormatRelativeTime(long utcTicks, DateTime? utcNowOverride = null)
        {
            var now = utcNowOverride ?? DateTime.UtcNow;
            if (utcTicks <= 0 || utcTicks >= now.Ticks)
                return "刚刚";

            var time = new DateTime(utcTicks, DateTimeKind.Utc);
            var age = now - time;
            if (age.TotalMinutes < 1)
                return "刚刚";
            if (age.TotalHours < 1)
                return $"{age.Minutes} 分钟前";
            if (age.TotalDays < 1)
                return $"{age.Hours} 小时前";
            if (age.Days == 1)
                return "昨天";
            if (age.Days < 7)
                return $"{age.Days} 天前";
            return time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
