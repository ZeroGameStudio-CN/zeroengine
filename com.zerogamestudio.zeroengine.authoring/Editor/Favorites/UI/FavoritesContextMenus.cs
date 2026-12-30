using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Favorites.Editor
{
    internal static class FavoritesContextMenus
    {
        [MenuItem("Assets/ZE 常用收藏/加入收藏", false, 18)]
        private static void AddSelectedToFavorites()
        {
            var targets = Selection.objects;
            if (targets == null || targets.Length == 0) return;
            var store = FavoritesStore.Shared;
            var r = store.AddObjects(targets);
            if (!r.Saved) FavoritesWindow.NotifyAction(string.IsNullOrEmpty(store.Health.WarningMessage) ? "保存收藏失败" : store.Health.WarningMessage);
            else if (r.EffectiveCount > 0) FavoritesWindow.NotifyAction($"已加入收藏（{r.EffectiveCount} 项）");
            else if (r.ExistingCount > 0) FavoritesWindow.NotifyAction("选中的资产已在收藏夹中");
        }

        [MenuItem("Assets/ZE 常用收藏/加入收藏", true)]
        private static bool ValidateAddSelectedToFavorites() =>
            Selection.objects != null && Selection.objects.Any(o => o != null && (AssetDatabase.Contains(o) || AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(o))));

        [MenuItem("Assets/ZE 常用收藏/加入指定分组…", false, 19)]
        private static void AddSelectedToGroupMenu()
        {
            var targets = Selection.objects?.Where(o => o != null).ToArray();
            if (targets == null || targets.Length == 0) return;
            var store = FavoritesStore.Shared;
            var menu = new GenericMenu();
            foreach (var g in store.Groups)
            {
                string gid = g.id, gname = g.name;
                menu.AddItem(new GUIContent(gname), false, () =>
                {
                    var r = store.AddObjects(targets, gid);
                    if (!r.Saved) FavoritesWindow.NotifyAction(string.IsNullOrEmpty(store.Health.WarningMessage) ? "目标分组已失效或保存收藏失败" : store.Health.WarningMessage);
                    else if (r.EffectiveCount > 0) FavoritesWindow.NotifyAction($"已加入「{gname}」（{r.EffectiveCount} 项）");
                    else if (r.ExistingCount > 0) FavoritesWindow.NotifyAction($"选中的资产已在「{gname}」中");
                });
            }
            if (store.Groups.Count > 0) menu.AddSeparator(string.Empty);
            menu.AddItem(new GUIContent("+ 新建分组并加入…"), false, () =>
                FavoritesPromptWindow.OpenGroupEditor("新建分组并收藏", string.Empty, FavoriteColorTag.Blue, (name, color) =>
                {
                    if (string.IsNullOrWhiteSpace(name)) return;
                    var r = store.CreateGroupWithObjects(name, color, targets, out var group);
                    FavoritesWindow.NotifyAction(r.Saved && group != null ? $"已新建「{group.name}」并加入 {r.EffectiveCount} 项"
                        : !string.IsNullOrEmpty(store.Health.WarningMessage) ? store.Health.WarningMessage
                        : r.RejectedCount > 0 ? "未找到可收藏的项目资产，未创建分组" : "新建分组并收藏失败");
                }));
            menu.ShowAsContext();
        }

        [MenuItem("Assets/ZE 常用收藏/加入指定分组…", true)]
        private static bool ValidateAddSelectedToGroupMenu() => ValidateAddSelectedToFavorites();
    }
}
