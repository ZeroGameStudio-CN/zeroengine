using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Favorites.Editor
{
    internal static class FavoritesUiResources
    {
        private const string StyleSheetPath = "Packages/com.zerogamestudio.zeroengine.authoring/Editor/Favorites/UI/ZeFavorites.uss";
        private static StyleSheet _sheet;
        private static bool _resolved;
        private static int _assetEpoch;
        private static readonly Dictionary<(string Guid, long LocalFileId), ResolvedFavoriteAsset> ResolveCache = new();
        private static readonly Dictionary<UnityEngine.Object, bool> DataToolkitCapCache = new();

        static FavoritesUiResources() => EditorApplication.projectChanged += Invalidate;

        public static void AttachStyles(VisualElement root)
        {
            ZeTheme.Attach(root);
            if (!_resolved)
            {
                _resolved = true;
                _sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
                if (_sheet == null)
                {
                    foreach (var guid in AssetDatabase.FindAssets("ZeFavorites t:StyleSheet"))
                    {
                        var path = AssetDatabase.GUIDToAssetPath(guid);
                        if (!string.IsNullOrEmpty(path) && path.EndsWith("ZeFavorites.uss", StringComparison.OrdinalIgnoreCase))
                        {
                            _sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                            if (_sheet != null) break;
                        }
                    }
                }
            }
            if (_sheet != null && !root.styleSheets.Contains(_sheet))
                root.styleSheets.Add(_sheet);
        }

        public static void Invalidate()
        {
            _sheet = null;
            _resolved = false;
            _assetEpoch++;
            ResolveCache.Clear();
            DataToolkitCapCache.Clear();
        }

        public static ResolvedFavoriteAsset ResolveCached(FavoriteEntry entry)
        {
            if (entry == null) return AssetIdentityUtility.Resolve(null);
            var key = (entry.guid ?? string.Empty, entry.localFileId);
            if (ResolveCache.TryGetValue(key, out var cached) &&
                (!cached.IsAvailable || cached.Asset != null))
            {
                return new ResolvedFavoriteAsset(entry, cached.Status, cached.CurrentPath, cached.Asset,
                    cached.OriginalName, cached.TypeLabel, cached.Kind);
            }
            var resolved = AssetIdentityUtility.Resolve(entry);
            ResolveCache[key] = resolved;
            return resolved;
        }

        public static bool CanOpenInDataToolkitCached(UnityEngine.Object asset)
        {
            if (asset == null) return false;
            if (DataToolkitCapCache.TryGetValue(asset, out bool can)) return can;
            can = DataToolkitBridge.CanOpenInDataToolkit(asset);
            DataToolkitCapCache[asset] = can;
            return can;
        }

        public static string GetGroupColorClass(FavoriteColorTag color) => color switch
        {
            FavoriteColorTag.Blue => "ze-fav-group--blue",
            FavoriteColorTag.Sage => "ze-fav-group--sage",
            FavoriteColorTag.Amber => "ze-fav-group--amber",
            FavoriteColorTag.Rose => "ze-fav-group--rose",
            FavoriteColorTag.Violet => "ze-fav-group--violet",
            _ => "ze-fav-group--slate"
        };

        public static string GetRowAccentClass(FavoriteColorTag color) => color switch
        {
            FavoriteColorTag.Blue => "ze-fav-row--accent-blue",
            FavoriteColorTag.Sage => "ze-fav-row--accent-sage",
            FavoriteColorTag.Amber => "ze-fav-row--accent-amber",
            FavoriteColorTag.Rose => "ze-fav-row--accent-rose",
            FavoriteColorTag.Violet => "ze-fav-row--accent-violet",
            _ => "ze-fav-row--accent-slate"
        };

        public static string GetColorDisplayName(FavoriteColorTag color) => color switch
        {
            FavoriteColorTag.Blue => "雾蓝",
            FavoriteColorTag.Sage => "青灰",
            FavoriteColorTag.Amber => "暖沙",
            FavoriteColorTag.Rose => "烟粉",
            FavoriteColorTag.Violet => "暮紫",
            _ => "岩灰"
        };

        public static Color GetMorandiColor(FavoriteColorTag color, bool isDark) => isDark
            ? color switch
            {
                FavoriteColorTag.Blue => new Color32(140, 169, 196, 255),
                FavoriteColorTag.Sage => new Color32(139, 179, 167, 255),
                FavoriteColorTag.Amber => new Color32(200, 162, 130, 255),
                FavoriteColorTag.Rose => new Color32(196, 154, 166, 255),
                FavoriteColorTag.Violet => new Color32(172, 160, 190, 255),
                _ => new Color32(143, 147, 156, 255)
            }
            : color switch
            {
                FavoriteColorTag.Blue => new Color32(70, 102, 130, 255),
                FavoriteColorTag.Sage => new Color32(55, 104, 92, 255),
                FavoriteColorTag.Amber => new Color32(148, 98, 62, 255),
                FavoriteColorTag.Rose => new Color32(146, 86, 104, 255),
                FavoriteColorTag.Violet => new Color32(108, 92, 134, 255),
                _ => new Color32(118, 120, 126, 255)
            };

        public static Texture GetThumbnail(UnityEngine.Object asset, string path, bool preferAssetPreview, out bool previewPending)
        {
            previewPending = false;
            if (asset != null)
            {
                if (preferAssetPreview && !(asset is DefaultAsset))
                {
                    var preview = AssetPreview.GetAssetPreview(asset);
                    if (preview != null) return preview;
#if UNITY_6000_4_OR_NEWER
                    if (AssetPreview.IsLoadingAssetPreview(asset.GetEntityId())) previewPending = true;
#else
                    if (AssetPreview.IsLoadingAssetPreview(asset.GetInstanceID())) previewPending = true;
#endif
                }
                var mini = AssetPreview.GetMiniThumbnail(asset);
                if (mini != null) return mini;
            }
            if (!string.IsNullOrEmpty(path))
            {
                var cached = AssetDatabase.GetCachedIcon(path);
                if (cached != null) return cached;
            }
            return EditorGUIUtility.IconContent("d_DefaultAsset Icon")?.image;
        }

        public static VisualElement CreateRowShell(
            ResolvedFavoriteAsset resolved,
            bool isCozy,
            FavoriteColorTag colorTag,
            string subtitle,
            string badgeText,
            bool isDataAsset,
            out Image thumb,
            out VisualElement meta,
            out bool previewPending)
        {
            var row = new VisualElement();
            row.AddToClassList("ze-fav-row");
            if (isCozy) row.AddToClassList("ze-fav-row--cozy");
            if (!resolved.IsAvailable) row.AddToClassList("ze-fav-row--missing");
            if (resolved.HasAlias) row.AddToClassList("ze-fav-row--aliased");
            row.AddToClassList(GetRowAccentClass(colorTag));

            thumb = new Image
            {
                image = GetThumbnail(resolved.Asset, resolved.CurrentPath, isCozy, out previewPending),
                scaleMode = ScaleMode.ScaleToFit
            };
            thumb.AddToClassList("ze-fav-row__thumb");
            row.Add(thumb);

            var copy = new VisualElement();
            copy.AddToClassList("ze-fav-row__copy");

            var titleLine = new VisualElement();
            titleLine.AddToClassList("ze-fav-row__title-line");
            var title = new Label(resolved.DisplayName) { enableRichText = false };
            title.AddToClassList("ze-fav-row__title");
            titleLine.Add(title);
            if (resolved.HasAlias)
            {
                var origin = new Label(resolved.OriginalName) { enableRichText = false };
                origin.AddToClassList("ze-fav-row__origin");
                titleLine.Add(origin);
            }
            copy.Add(titleLine);

            if (!string.IsNullOrEmpty(subtitle))
            {
                var sub = new Label(subtitle) { enableRichText = false };
                sub.AddToClassList("ze-fav-row__sub");
                if (!resolved.IsAvailable) sub.AddToClassList("ze-fav-row__sub--missing");
                copy.Add(sub);
            }
            row.Add(copy);

            meta = new VisualElement();
            meta.AddToClassList("ze-fav-row__meta");
            if (!string.IsNullOrEmpty(badgeText))
            {
                var kind = new Label(badgeText) { enableRichText = false };
                kind.AddToClassList("ze-fav-row__kind");
                if (!resolved.IsAvailable) kind.AddToClassList("ze-fav-row__kind--missing");
                else if (isDataAsset) kind.AddToClassList("ze-fav-row__kind--data");
                else if (resolved.Kind == FavoriteAssetKind.Prefab) kind.AddToClassList("ze-fav-row__kind--prefab");
                else if (resolved.Kind == FavoriteAssetKind.Scene) kind.AddToClassList("ze-fav-row__kind--scene");
                meta.Add(kind);
            }
            row.Add(meta);
            return row;
        }
    }

    internal static class FavoritesViewPrefs
    {
        private const string DensityKey = "ZE.Favorites.Density";
        private const string SortKey = "ZE.Favorites.SortMode";
        private const string TabKey = "ZE.Favorites.ActiveTab";

        public static FavoriteDensity Density
        {
            get => (FavoriteDensity)Mathf.Clamp(EditorPrefs.GetInt(DensityKey, (int)FavoriteDensity.Cozy), 0, 1);
            set => EditorPrefs.SetInt(DensityKey, (int)value);
        }

        public static FavoriteSortMode SortMode
        {
            get => (FavoriteSortMode)Mathf.Clamp(EditorPrefs.GetInt(SortKey, (int)FavoriteSortMode.Manual), 0, 3);
            set => EditorPrefs.SetInt(SortKey, (int)value);
        }

        public static int ActiveTab
        {
            get => Mathf.Clamp(EditorPrefs.GetInt(TabKey, 0), 0, 1);
            set => EditorPrefs.SetInt(TabKey, Mathf.Clamp(value, 0, 1));
        }

        public static string GetSortLabel(FavoriteSortMode mode) => mode switch
        {
            FavoriteSortMode.Name => "名称",
            FavoriteSortMode.Type => "类型",
            FavoriteSortMode.DateAdded => "收藏时间",
            _ => "手动"
        };
    }
}
