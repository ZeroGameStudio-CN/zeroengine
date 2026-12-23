using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Favorites.Editor
{
    [EditorWorkspacePanelProvider("zeroengine.favorites")]
    public sealed class FavoritesDashboardPanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId)
        {
            return panelId == "favorites" ? new FavoritesDashboardPanel() : null;
        }
    }

    /// <summary>
    /// Native Precision Studio UI Toolkit workspace panel for ZeroEngine Dashboard (ZGS > 工作台),
    /// sharing <see cref="FavoritesWorkspaceView"/> directly with <see cref="FavoritesWindow"/>
    /// while preserving legacy IMGUI <see cref="OnGUI"/> fallback for older Dashboard hosts.
    /// </summary>
    public sealed class FavoritesDashboardPanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceFullWidthPanel
    {
        private EditorWorkspacePanelContext _context;
        private FavoritesWorkspaceView _workspaceView;
        private string _search = string.Empty;
        private int _activeTab;
        private Vector2 _scroll;
        private Action _pendingAction;
        private int _pendingMainThreadRepaint;
        private volatile bool _isActive;

        public float RefreshInterval => 0f;

        public void Activate(EditorWorkspacePanelContext context)
        {
            _context = context;
            _isActive = true;
            FavoritesStore.Shared.Changed -= RequestRepaint;
            FavoritesStore.Shared.Changed += RequestRepaint;
            FavoritesStore.Shared.StateRefreshed -= RequestRepaint;
            FavoritesStore.Shared.StateRefreshed += RequestRepaint;
            PrefabHistoryStore.Shared.Changed -= RequestRepaint;
            PrefabHistoryStore.Shared.Changed += RequestRepaint;
            PrefabHistoryStore.Shared.StateRefreshed -= RequestRepaint;
            PrefabHistoryStore.Shared.StateRefreshed += RequestRepaint;
            EditorApplication.update -= PumpMainThreadRepaint;
            EditorApplication.update += PumpMainThreadRepaint;
        }

        public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            _context = context;
            _workspaceView?.Dispose();
            _workspaceView = new FavoritesWorkspaceView(
                isEmbedded: true,
                routeNavigator: context.Owner as IEditorWorkspaceRouteNavigator,
                onPopOutStandalone: () => FavoritesWindow.Open());
            return _workspaceView;
        }

        public void Deactivate()
        {
            _isActive = false;
            _workspaceView?.Dispose();
            _workspaceView = null;
            Interlocked.Exchange(ref _pendingMainThreadRepaint, 0);
            EditorApplication.update -= PumpMainThreadRepaint;
            FavoritesStore.Shared.Changed -= RequestRepaint;
            FavoritesStore.Shared.StateRefreshed -= RequestRepaint;
            PrefabHistoryStore.Shared.Changed -= RequestRepaint;
            PrefabHistoryStore.Shared.StateRefreshed -= RequestRepaint;
            _context = null;
        }

        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }

        public void Dispose()
        {
            Deactivate();
        }

        private void RequestRepaint()
        {
            if (!_isActive)
                return;

            // Worker-thread safe: set atomic flag only; main-thread EditorApplication.update drains it.
            Interlocked.Exchange(ref _pendingMainThreadRepaint, 1);
        }

        private void PumpMainThreadRepaint()
        {
            if (!_isActive)
            {
                Interlocked.Exchange(ref _pendingMainThreadRepaint, 0);
                return;
            }

            if (Interlocked.Exchange(ref _pendingMainThreadRepaint, 0) != 0)
                _context?.RequestRepaint();
        }

        private void NotifyHost(string message)
        {
            FavoritesWindow.NotifyAction(message, _context?.Owner as EditorWindow);
        }

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            _context = context;
            _pendingAction = null;
            var store = FavoritesStore.Shared;
            var navigator = context?.Owner as IEditorWorkspaceRouteNavigator;

            EditorUiGUILayout.Header(
                "常用收藏",
                "按任务分组管理个人 Prefab、配置表、场景与目录（本地 UserSettings 隔离存储）。");

            var history = PrefabHistoryStore.Shared;
            bool showHistoryWarning = _activeTab == 1 && history.Health.HasWarning;
            var activeHealth = showHistoryWarning ? history.Health : store.Health;
            if (activeHealth.HasWarning)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.HelpBox(activeHealth.WarningMessage, MessageType.Warning);
                    if (activeHealth.CanReset &&
                        GUILayout.Button("备份并重置", GUILayout.Width(84f), GUILayout.Height(36f)))
                    {
                        bool targetHistory = showHistoryWarning;
                        _pendingAction = () =>
                        {
                            if (EditorUtility.DisplayDialog("备份并重置", "原文件将被备份留存，并重建空白本地文件。是否继续？", "确认", "取消"))
                            {
                                bool ok = targetHistory ? history.ResetCorruptedStorage() : store.ResetCorruptedStorage();
                                if (ok)
                                {
                                    NotifyHost("已备份原文件并重置存储");
                                }
                                else
                                {
                                    string warning = targetHistory ? history.Health.WarningMessage : store.Health.WarningMessage;
                                    NotifyHost(string.IsNullOrEmpty(warning) ? "重置失败，原文件保持未修改" : "重置未执行：" + warning);
                                }
                            }
                        };
                    }
                    else if (!activeHealth.CanWrite && !activeHealth.CanReset &&
                        GUILayout.Button("重新加载", GUILayout.Width(72f), GUILayout.Height(36f)))
                    {
                        bool targetHistory = showHistoryWarning;
                        _pendingAction = () =>
                        {
                            if (targetHistory)
                            {
                                history.Reload();
                                NotifyHost(history.Health.CanWrite
                                    ? "已重新读取最近 Prefab 历史文件"
                                    : (string.IsNullOrEmpty(history.Health.WarningMessage) ? "仍无法写入历史文件" : history.Health.WarningMessage));
                            }
                            else
                            {
                                store.Reload();
                                NotifyHost(store.Health.CanWrite
                                    ? "已重新读取收藏文件"
                                    : (string.IsNullOrEmpty(store.Health.WarningMessage) ? "仍无法写入收藏文件" : store.Health.WarningMessage));
                            }
                        };
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("弹出独立停靠窗", EditorStyles.toolbarButton, GUILayout.Width(104f)))
                    _pendingAction = () => FavoritesWindow.Open();
                if (GUILayout.Button("快捷浮窗 (Alt+Shift+F)", EditorStyles.toolbarButton, GUILayout.Width(144f)))
                    _pendingAction = () => FavoritesQuickPopup.Open();
                GUILayout.Space(6f);
                if (GUILayout.Button("+ 新建分组", EditorStyles.toolbarButton, GUILayout.Width(76f)))
                {
                    _pendingAction = () => FavoritesPromptWindow.OpenGroupEditor("新建收藏分组", string.Empty, FavoriteColorTag.Blue, (name, color) =>
                    {
                        if (!string.IsNullOrWhiteSpace(name))
                            store.CreateGroup(name, color);
                    });
                }
                if (GUILayout.Button("+ 收藏当前选中", EditorStyles.toolbarButton, GUILayout.Width(96f)))
                {
                    var selectedSnapshot = Selection.objects?.ToArray();
                    _pendingAction = () => store.AddObjects(selectedSnapshot);
                }
                GUILayout.FlexibleSpace();
                if (_activeTab == 1)
                {
                    if (GUILayout.Button("清空历史", EditorStyles.toolbarButton, GUILayout.Width(64f)))
                    {
                        _pendingAction = () =>
                        {
                            if (EditorUtility.DisplayDialog("清空历史", "确认清空全部最近 Prefab 记录？", "清空", "取消"))
                            {
                                if (history.TryClear())
                                    NotifyHost("已清空最近 Prefab 历史");
                                else
                                    NotifyHost(string.IsNullOrEmpty(history.Health.WarningMessage)
                                        ? "清空最近 Prefab 历史失败，已同步最新状态"
                                        : history.Health.WarningMessage);
                            }
                        };
                    }
                }
                else if (GUILayout.Button("清理失效项", EditorStyles.toolbarButton, GUILayout.Width(74f)))
                {
                    _pendingAction = () =>
                    {
                        int missing = store.Entries.Count(e => !AssetIdentityUtility.Resolve(e).IsAvailable);
                        if (missing > 0 && EditorUtility.DisplayDialog("清理失效收藏", $"将移除 {missing} 条当前分支不可用的收藏记录，是否继续？", "移除", "取消"))
                            store.RemoveMissingEntries();
                    };
                }
            }

            EditorGUILayout.Space(4f);
            using (new EditorGUILayout.HorizontalScope())
            {
                _activeTab = GUILayout.Toolbar(_activeTab, new[] { $"收藏夹 ({store.Entries.Count})", $"最近 Prefab ({PrefabHistoryStore.Shared.Entries.Count})" }, GUILayout.Width(260f));
                GUILayout.Space(8f);
                _search = EditorGUILayout.TextField(_search, GUI.skin.FindStyle("ToolbarSearchTextField") ?? EditorStyles.toolbarSearchField);
                if (!string.IsNullOrEmpty(_search) && GUILayout.Button("×", GUILayout.Width(22f)))
                    _search = string.Empty;
            }

            EditorGUILayout.Space(4f);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_activeTab == 0)
                DrawFavoritesList(store, navigator);
            else
                DrawPrefabHistoryList(store);
            EditorGUILayout.EndScrollView();

            if (_pendingAction != null)
            {
                var action = _pendingAction;
                _pendingAction = null;
                action();
            }
        }

        private void DrawFavoritesList(FavoritesStore store, IEditorWorkspaceRouteNavigator navigator)
        {
            if (store.Entries.Count == 0 && store.Groups.Count == 0)
            {
                EditorGUILayout.HelpBox("暂无个人收藏。点击上方「弹出独立停靠窗」并拖入 Prefab/配置表，或在 Project 窗口右键「ZE 常用收藏 → 加入收藏」。", MessageType.Info);
                return;
            }

            var ungrouped = store.GetEntriesInGroup(null);
            DrawGroupSection(store, null, "未分组", ungrouped, navigator);

            foreach (var group in store.Groups)
            {
                var entries = store.GetEntriesInGroup(group.id);
                DrawGroupSection(store, group, group.name, entries, navigator);
            }
        }

        private void DrawGroupSection(
            FavoritesStore store,
            FavoriteGroup group,
            string title,
            IReadOnlyList<FavoriteEntry> entries,
            IEditorWorkspaceRouteNavigator navigator)
        {
            bool searching = !string.IsNullOrWhiteSpace(_search);
            bool collapsed = group != null && group.collapsed && !searching;
            List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)> matched = null;
            int displayCount;

            if (collapsed)
            {
                displayCount = entries.Count;
            }
            else
            {
                matched = new List<(FavoriteEntry Entry, ResolvedFavoriteAsset Resolved)>();
                foreach (var entry in entries)
                {
                    var resolved = AssetIdentityUtility.Resolve(entry);
                    var groupNames = store.GetGroupNamesForEntry(entry);
                    if (AssetIdentityUtility.MatchesQuery(entry, resolved, _search, null, groupNames))
                        matched.Add((entry, resolved));
                }

                displayCount = matched.Count;
                if (group == null && displayCount == 0) return;
                if (searching && displayCount == 0) return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (group != null)
                    {
                        bool nextExpanded = EditorGUILayout.Foldout(!collapsed, $"{title} ({displayCount})", true, EditorStyles.foldoutHeader);
                        if (nextExpanded == collapsed && !searching)
                        {
                            string capturedGroupId = group.id;
                            bool targetCollapsed = !nextExpanded;
                            _pendingAction = () => store.SetGroupCollapsed(capturedGroupId, targetCollapsed);
                        }
                    }
                    else
                    {
                        EditorGUILayout.LabelField($"{title} ({displayCount})", EditorStyles.boldLabel);
                    }

                    GUILayout.FlexibleSpace();
                    if (group != null && GUILayout.Button("删除", EditorStyles.miniButton, GUILayout.Width(42f)))
                    {
                        string capturedGroupId = group.id;
                        string capturedGroupName = group.name;
                        _pendingAction = () =>
                        {
                            if (EditorUtility.DisplayDialog("删除分组", $"删除分组「{capturedGroupName}」？（组内资产将保留为未分组或保留在其他分组中）", "删除", "取消"))
                            {
                                if (!store.DeleteGroup(capturedGroupId, deleteExclusiveEntries: false))
                                {
                                    string reason = string.IsNullOrEmpty(store.Health.WarningMessage)
                                        ? $"目标分组「{capturedGroupName}」已失效或删除失败"
                                        : store.Health.WarningMessage;
                                    NotifyHost(reason);
                                }
                            }
                        };
                    }
                }

                if (!collapsed)
                {
                    if (matched.Count == 0)
                    {
                        EditorGUILayout.LabelField("  （空分组）", EditorStyles.miniLabel);
                    }
                    else
                    {
                        foreach (var pair in matched)
                            DrawEntryRow(store, group?.id, pair.Entry, pair.Resolved, navigator);
                    }
                }
            }
        }

        private void DrawEntryRow(
            FavoritesStore store,
            string groupId,
            FavoriteEntry entry,
            ResolvedFavoriteAsset resolved,
            IEditorWorkspaceRouteNavigator navigator)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var icon = FavoritesUiResources.GetThumbnail(resolved.Asset, resolved.CurrentPath, false, out _);
                GUILayout.Label(icon, GUILayout.Width(18f), GUILayout.Height(18f));

                string label = resolved.HasAlias
                    ? $"{resolved.DisplayName}  ({resolved.OriginalName})"
                    : resolved.DisplayName;
                if (!resolved.IsAvailable)
                    label = "[暂不可用] " + label;

                using (new EditorGUI.DisabledScope(!resolved.IsAvailable))
                {
                    if (GUILayout.Button(new GUIContent(label, resolved.IsAvailable ? resolved.CurrentPath : entry.lastKnownPath), EditorStyles.label, GUILayout.ExpandWidth(true)))
                        AssetIdentityUtility.PingAsset(resolved);
                }

                GUILayout.Label(AssetIdentityUtility.GetKindDisplayLabel(resolved.Kind), EditorStyles.miniLabel, GUILayout.Width(44f));

                using (new EditorGUI.DisabledScope(!resolved.IsAvailable))
                {
                    string actionLabel = AssetIdentityUtility.GetPrimaryActionLabel(resolved);
                    if (GUILayout.Button(actionLabel, EditorStyles.miniButton, GUILayout.Width(58f)))
                    {
                        var capturedResolved = resolved;
                        _pendingAction = () => AssetIdentityUtility.ExecutePrimaryAction(capturedResolved, navigator);
                    }
                }

                if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(22f)))
                {
                    string capturedEntryId = entry.id;
                    string capturedGroupId = groupId;
                    _pendingAction = () =>
                    {
                        if (string.IsNullOrEmpty(capturedGroupId))
                            store.RemoveEntry(capturedEntryId);
                        else
                            store.RemoveEntryFromGroup(capturedEntryId, capturedGroupId);
                    };
                }
            }
        }

        private void DrawPrefabHistoryList(FavoritesStore store)
        {
            var entries = PrefabHistoryStore.Shared.Entries;
            if (entries.Count == 0)
            {
                EditorGUILayout.HelpBox("打开任意 Prefab 编辑后，此处将自动记录最近使用历史。", MessageType.Info);
                return;
            }

            foreach (var hist in entries)
            {
                var temp = new FavoriteEntry
                {
                    guid = hist.guid,
                    lastKnownPath = hist.lastKnownPath,
                    lastKnownName = hist.lastKnownName,
                    assetTypeName = "GameObject",
                    kind = FavoriteAssetKind.Prefab
                };
                var resolved = AssetIdentityUtility.Resolve(temp);
                if (!AssetIdentityUtility.MatchesQuery(temp, resolved, _search, null))
                    continue;

                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    var icon = FavoritesUiResources.GetThumbnail(resolved.Asset, resolved.CurrentPath, false, out _);
                    GUILayout.Label(icon, GUILayout.Width(18f), GUILayout.Height(18f));
                    string text = resolved.IsAvailable ? resolved.OriginalName : $"[暂不可用] {hist.lastKnownName}";
                    GUILayout.Label(new GUIContent(text, resolved.IsAvailable ? resolved.CurrentPath : hist.lastKnownPath), GUILayout.ExpandWidth(true));
                    GUILayout.Label(AssetIdentityUtility.FormatRelativeTime(hist.lastOpenedUtcTicks), EditorStyles.miniLabel, GUILayout.Width(64f));

                    bool fav = store.FindMainEntryByGuid(hist.guid) != null;
                    if (GUILayout.Button(fav ? "★" : "☆", EditorStyles.miniButton, GUILayout.Width(26f)))
                    {
                        string capturedGuid = hist.guid;
                        var capturedAsset = resolved.Asset;
                        bool capturedAvailable = resolved.IsAvailable;
                        _pendingAction = () =>
                        {
                            var currentFav = store.FindMainEntryByGuid(capturedGuid);
                            if (currentFav != null)
                                store.RemoveEntry(currentFav.id);
                            else if (capturedAvailable && capturedAsset != null)
                                store.AddObject(capturedAsset);
                        };
                    }

                    using (new EditorGUI.DisabledScope(!resolved.IsAvailable))
                    {
                        if (GUILayout.Button("编辑", EditorStyles.miniButton, GUILayout.Width(44f)))
                        {
                            var capturedResolved = resolved;
                            _pendingAction = () => AssetIdentityUtility.ExecutePrimaryAction(capturedResolved);
                        }
                    }
                }
            }
        }
    }
}
