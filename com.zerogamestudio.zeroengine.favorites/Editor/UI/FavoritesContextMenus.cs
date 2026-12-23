using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Favorites.Editor
{
    /// <summary>
    /// Project Window context menu actions for pinning selected assets or folders directly into ZE Favorites.
    /// </summary>
    internal static class FavoritesContextMenus
    {
        [MenuItem("Assets/ZE 常用收藏/加入收藏", false, 18)]
        private static void AddSelectedToFavorites()
        {
            var targets = Selection.objects;
            if (targets == null || targets.Length == 0) return;

            var store = FavoritesStore.Shared;
            var result = store.AddObjects(targets);
            if (!result.Saved)
            {
                FavoritesWindow.NotifyAction(string.IsNullOrEmpty(store.Health.WarningMessage)
                    ? "保存收藏失败"
                    : store.Health.WarningMessage);
                return;
            }

            if (result.EffectiveCount > 0)
                FavoritesWindow.NotifyAction($"已加入收藏（{result.EffectiveCount} 项）");
            else if (result.ExistingCount > 0)
                FavoritesWindow.NotifyAction("选中的资产已在收藏夹中");
        }

        [MenuItem("Assets/ZE 常用收藏/加入收藏", true)]
        private static bool ValidateAddSelectedToFavorites()
        {
            return Selection.objects != null &&
                   Selection.objects.Any(obj => obj != null &&
                       (AssetDatabase.Contains(obj) || AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(obj))));
        }

        [MenuItem("Assets/ZE 常用收藏/加入指定分组…", false, 19)]
        private static void AddSelectedToGroupMenu()
        {
            var targets = Selection.objects?.Where(o => o != null).ToArray();
            if (targets == null || targets.Length == 0) return;

            var store = FavoritesStore.Shared;
            var menu = new GenericMenu();
            var groups = store.Groups;
            foreach (var g in groups)
            {
                string gid = g.id;
                string gname = g.name;
                menu.AddItem(new GUIContent(gname), false, () =>
                {
                    var result = store.AddObjects(targets, gid);
                    if (!result.Saved)
                    {
                        FavoritesWindow.NotifyAction(string.IsNullOrEmpty(store.Health.WarningMessage)
                            ? "目标分组已失效或保存收藏失败"
                            : store.Health.WarningMessage);
                        return;
                    }

                    if (result.EffectiveCount > 0)
                        FavoritesWindow.NotifyAction($"已加入「{gname}」（{result.EffectiveCount} 项）");
                    else if (result.ExistingCount > 0)
                        FavoritesWindow.NotifyAction($"选中的资产已在「{gname}」中");
                });
            }

            if (groups.Count > 0) menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("+ 新建分组并加入…"), false, () =>
            {
                FavoritesPromptWindow.OpenGroupEditor("新建分组并收藏", string.Empty, FavoriteColorTag.Blue, (name, color) =>
                {
                    if (string.IsNullOrWhiteSpace(name)) return;
                    var result = store.CreateGroupWithObjects(name, color, targets, out var group);
                    if (result.Saved && group != null)
                    {
                        FavoritesWindow.NotifyAction($"已新建「{group.name}」并加入 {result.EffectiveCount} 项");
                    }
                    else
                    {
                        FavoritesWindow.NotifyAction(string.IsNullOrEmpty(store.Health.WarningMessage)
                            ? (result.RejectedCount > 0 ? "未找到可收藏的项目资产，未创建分组" : "新建分组并收藏失败")
                            : store.Health.WarningMessage);
                    }
                });
            });

            menu.ShowAsContext();
        }

        [MenuItem("Assets/ZE 常用收藏/加入指定分组…", true)]
        private static bool ValidateAddSelectedToGroupMenu() => ValidateAddSelectedToFavorites();
    }
}
