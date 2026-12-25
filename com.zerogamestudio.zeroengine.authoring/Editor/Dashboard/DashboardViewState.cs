using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Editor
{
    internal readonly struct DashboardWorkspaceOriginPresentation
    {
        internal DashboardWorkspaceOriginPresentation(string shortLabel, string longLabel, string tooltip)
        {
            ShortLabel = shortLabel ?? string.Empty;
            LongLabel = longLabel ?? string.Empty;
            Tooltip = tooltip ?? string.Empty;
        }

        internal string ShortLabel { get; }
        internal string LongLabel { get; }
        internal string Tooltip { get; }
    }

    internal sealed class DashboardViewState
    {
        internal const float DefaultWorkspaceSidebarWidth = 244f;

        internal int Page;
        internal string Search = string.Empty;
        internal string SelectedPanelFullId = string.Empty;
        internal string[] WorkspaceModuleOrder = Array.Empty<string>();
        internal string[] WorkspacePanelOrder = Array.Empty<string>();
        internal string[] CollapsedWorkspaceModuleIds = Array.Empty<string>();
        internal float WorkspaceSidebarWidth = DefaultWorkspaceSidebarWidth;
        internal Vector2 SystemScroll;
        internal Vector2 WorkspaceNavigationScroll;
        internal Vector2 WorkspaceContentScroll;
        internal Vector2 ContextScroll;
        internal string RouteSourceModuleId = string.Empty;
        internal string RouteSourcePanelId = string.Empty;
        internal string RouteSourceSubrouteId = string.Empty;
        internal string RouteSourceDisplayName = string.Empty;
    }

    internal static class DashboardViewStateStore
    {
        private const string DefaultPrefix = "ZGS.Workbench.";
        private const int CurrentNavigationVersion = 3;

        internal static DashboardViewState Load(string prefix = DefaultPrefix)
        {
            prefix = NormalizePrefix(prefix);
            int navigationVersion = EditorPrefs.GetInt(prefix + "NavigationVersion", 0);
            int page = EditorPrefs.GetInt(prefix + "Page", 0);
            if (navigationVersion < 1)
            {
                if (page == 1)
                {
                    page = 0;
                }
                else if (page == 2)
                {
                    page = 1;
                }
                else if (page >= 3)
                {
                    page = 2;
                }
            }
            if (navigationVersion < 3 && page >= 2)
                page = 0;
            page = Mathf.Clamp(page, 0, 1);
            return new DashboardViewState
            {
                Page = page,
                Search = EditorPrefs.GetString(prefix + "Search", string.Empty),
                SelectedPanelFullId = EditorPrefs.GetString(prefix + "SelectedPanel", string.Empty),
                WorkspaceModuleOrder = LoadStringList(prefix + "WorkspaceModuleOrder"),
                WorkspacePanelOrder = LoadStringList(prefix + "WorkspacePanelOrder"),
                CollapsedWorkspaceModuleIds = LoadStringList(prefix + "CollapsedWorkspaceModuleIds"),
                WorkspaceSidebarWidth = EditorPrefs.GetFloat(
                    prefix + "WorkspaceSidebarWidth",
                    DashboardViewState.DefaultWorkspaceSidebarWidth),
                SystemScroll = LoadVector(prefix + "SystemScroll"),
                WorkspaceNavigationScroll = LoadVector(prefix + "WorkspaceNavigationScroll"),
                WorkspaceContentScroll = LoadVector(prefix + "WorkspaceContentScroll"),
                ContextScroll = LoadVector(prefix + "ContextScroll"),
                RouteSourceModuleId = EditorPrefs.GetString(prefix + "RouteSourceModuleId", string.Empty),
                RouteSourcePanelId = EditorPrefs.GetString(prefix + "RouteSourcePanelId", string.Empty),
                RouteSourceSubrouteId = EditorPrefs.GetString(prefix + "RouteSourceSubrouteId", string.Empty),
                RouteSourceDisplayName = EditorPrefs.GetString(prefix + "RouteSourceDisplayName", string.Empty)
            };
        }

        internal static void Save(DashboardViewState state, string prefix = DefaultPrefix)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            prefix = NormalizePrefix(prefix);
            EditorPrefs.SetInt(prefix + "NavigationVersion", CurrentNavigationVersion);
            EditorPrefs.SetInt(prefix + "Page", state.Page);
            EditorPrefs.SetString(prefix + "Search", state.Search ?? string.Empty);
            DeleteAllToolsState(prefix);
            EditorPrefs.SetString(prefix + "SelectedPanel", state.SelectedPanelFullId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourceModuleId", state.RouteSourceModuleId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourcePanelId", state.RouteSourcePanelId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourceSubrouteId", state.RouteSourceSubrouteId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourceDisplayName", state.RouteSourceDisplayName ?? string.Empty);
            EditorPrefs.SetString(
                prefix + "WorkspaceModuleOrder",
                string.Join("\n", state.WorkspaceModuleOrder ?? Array.Empty<string>()));
            EditorPrefs.SetString(
                prefix + "WorkspacePanelOrder",
                string.Join("\n", state.WorkspacePanelOrder ?? Array.Empty<string>()));
            EditorPrefs.SetString(
                prefix + "CollapsedWorkspaceModuleIds",
                string.Join("\n", state.CollapsedWorkspaceModuleIds ?? Array.Empty<string>()));
            EditorPrefs.SetFloat(prefix + "WorkspaceSidebarWidth", state.WorkspaceSidebarWidth);
            SaveVector(prefix + "SystemScroll", state.SystemScroll);
            SaveVector(prefix + "WorkspaceNavigationScroll", state.WorkspaceNavigationScroll);
            SaveVector(prefix + "WorkspaceContentScroll", state.WorkspaceContentScroll);
            SaveVector(prefix + "ContextScroll", state.ContextScroll);
        }

        internal static void Delete(string prefix)
        {
            prefix = NormalizePrefix(prefix);
            string[] scalarKeys =
            {
                "NavigationVersion", "Page", "Search", "SelectedPanel",
                "WorkspaceModuleOrder", "WorkspacePanelOrder", "CollapsedWorkspaceModuleIds",
                "WorkspaceSidebarWidth", "RouteSourceModuleId", "RouteSourcePanelId",
                "RouteSourceSubrouteId", "RouteSourceDisplayName"
            };
            foreach (string key in scalarKeys)
                EditorPrefs.DeleteKey(prefix + key);
            DeleteAllToolsState(prefix);
            foreach (string key in new[]
                     {
                         "SystemScroll", "WorkspaceNavigationScroll",
                         "WorkspaceContentScroll", "ContextScroll"
                     })
            {
                EditorPrefs.DeleteKey(prefix + key + "X");
                EditorPrefs.DeleteKey(prefix + key + "Y");
            }
        }

        private static void DeleteAllToolsState(string prefix)
        {
            foreach (string key in new[]
                     {
                         "HomeView", "SelectedCategory", "SelectedScope", "SelectedSafety",
                         "SelectedAvailability", "ShowAdvanced", "ShowMaintenance"
                     })
            {
                EditorPrefs.DeleteKey(prefix + key);
            }
            foreach (string key in new[] { "ModuleScroll", "ContentScroll" })
            {
                EditorPrefs.DeleteKey(prefix + key + "X");
                EditorPrefs.DeleteKey(prefix + key + "Y");
            }
        }

        private static Vector2 LoadVector(string key)
        {
            return new Vector2(EditorPrefs.GetFloat(key + "X", 0f), EditorPrefs.GetFloat(key + "Y", 0f));
        }

        private static string[] LoadStringList(string key)
        {
            return EditorPrefs.GetString(key, string.Empty)
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static void SaveVector(string key, Vector2 value)
        {
            EditorPrefs.SetFloat(key + "X", value.x);
            EditorPrefs.SetFloat(key + "Y", value.y);
        }

        private static string NormalizePrefix(string prefix)
        {
            return string.IsNullOrWhiteSpace(prefix) ? DefaultPrefix : prefix;
        }
    }

    internal static class DashboardWorkspaceOrder
    {
        internal static string[] Visible(IEnumerable<string> preferredOrder, IEnumerable<string> availableOrder)
        {
            string[] available = Normalize(availableOrder);
            var availableSet = new HashSet<string>(available, StringComparer.Ordinal);
            return Reconcile(preferredOrder, available)
                .Where(availableSet.Contains)
                .ToArray();
        }

        internal static string[] Move(
            IEnumerable<string> preferredOrder,
            IEnumerable<string> availableOrder,
            string draggedId,
            string targetId,
            bool before)
        {
            string[] available = Normalize(availableOrder);
            var availableSet = new HashSet<string>(available, StringComparer.Ordinal);
            List<string> order = Reconcile(preferredOrder, available).ToList();
            if (string.IsNullOrEmpty(draggedId) ||
                string.IsNullOrEmpty(targetId) ||
                string.Equals(draggedId, targetId, StringComparison.Ordinal) ||
                !availableSet.Contains(draggedId) ||
                !availableSet.Contains(targetId))
            {
                return order.ToArray();
            }

            order.Remove(draggedId);
            int targetIndex = order.IndexOf(targetId);
            order.Insert(before ? targetIndex : targetIndex + 1, draggedId);
            return order.ToArray();
        }

        private static string[] Reconcile(IEnumerable<string> preferredOrder, IEnumerable<string> availableOrder)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in Normalize(preferredOrder))
            {
                if (seen.Add(id))
                    result.Add(id);
            }
            foreach (string id in Normalize(availableOrder))
            {
                if (seen.Add(id))
                    result.Add(id);
            }
            return result.ToArray();
        }

        private static string[] Normalize(IEnumerable<string> ids)
        {
            return (ids ?? Array.Empty<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
    }

    internal readonly struct DashboardWorkspacePanelLayout
    {
        internal DashboardWorkspacePanelLayout(Rect handleRect, Rect buttonRect, Rect selectionRect)
        {
            HandleRect = handleRect;
            ButtonRect = buttonRect;
            SelectionRect = selectionRect;
        }

        internal Rect HandleRect { get; }
        internal Rect ButtonRect { get; }
        internal Rect SelectionRect { get; }
    }

    internal readonly struct DashboardWorkspaceSplitLayout
    {
        internal DashboardWorkspaceSplitLayout(float sidebarWidth, float contentWidth)
        {
            SidebarWidth = sidebarWidth;
            ContentWidth = contentWidth;
        }

        internal float SidebarWidth { get; }
        internal float ContentWidth { get; }
    }

    internal static class DashboardWorkspaceLayout
    {
        internal static DashboardWorkspaceSplitLayout CalculateSplitLayout(
            float windowWidth,
            float preferredSidebarWidth,
            float chromeWidth,
            float sidebarMinWidth,
            float sidebarMaxWidth,
            float sidebarMaximumFraction)
        {
            float availableWidth = Mathf.Max(2f, windowWidth - Mathf.Max(0f, chromeWidth));
            float sidebarLimit = Mathf.Min(
                Mathf.Max(1f, sidebarMaxWidth),
                availableWidth * Mathf.Clamp(sidebarMaximumFraction, 0.1f, 0.9f));
            float responsiveMinimum = Mathf.Min(Mathf.Max(1f, sidebarMinWidth), sidebarLimit);
            float sidebarWidth = Mathf.Clamp(preferredSidebarWidth, responsiveMinimum, sidebarLimit);
            return new DashboardWorkspaceSplitLayout(
                sidebarWidth,
                Mathf.Max(1f, availableWidth - sidebarWidth));
        }

        internal static DashboardWorkspacePanelLayout CalculatePanelLayout(
            Rect rowRect,
            float handleInset,
            float handleWidth,
            float gap,
            float rightInset,
            float verticalInset,
            float selectionWidth)
        {
            float safeHandleInset = Mathf.Max(0f, handleInset);
            float safeHandleWidth = Mathf.Max(0f, handleWidth);
            float safeGap = Mathf.Max(0f, gap);
            float safeRightInset = Mathf.Max(0f, rightInset);
            float safeVerticalInset = Mathf.Clamp(verticalInset, 0f, Mathf.Max(0f, (rowRect.height - 1f) * 0.5f));
            float buttonRight = Mathf.Max(rowRect.x + 1f, rowRect.xMax - safeRightInset);
            float buttonX = Mathf.Min(
                rowRect.x + safeHandleInset + safeHandleWidth + safeGap,
                buttonRight - 1f);
            float handleX = Mathf.Min(rowRect.x + safeHandleInset, buttonX);
            float actualHandleWidth = Mathf.Min(safeHandleWidth, Mathf.Max(0f, buttonX - safeGap - handleX));
            Rect handleRect = new Rect(
                handleX,
                rowRect.y,
                actualHandleWidth,
                rowRect.height);
            Rect buttonRect = new Rect(
                buttonX,
                rowRect.y + safeVerticalInset,
                buttonRight - buttonX,
                Mathf.Max(1f, rowRect.height - safeVerticalInset * 2f));
            float safeSelectionWidth = Mathf.Min(Mathf.Max(1f, selectionWidth), buttonRect.width);
            Rect selectionRect = new Rect(
                buttonRect.x,
                buttonRect.y + 1f,
                safeSelectionWidth,
                Mathf.Max(1f, buttonRect.height - 2f));
            return new DashboardWorkspacePanelLayout(handleRect, buttonRect, selectionRect);
        }
    }

    internal static class DashboardWorkspaceFoldout
    {
        internal static bool IsExpanded(IEnumerable<string> collapsedModuleIds, string moduleId, bool searchActive)
        {
            return searchActive || !(collapsedModuleIds ?? Array.Empty<string>())
                .Contains(moduleId, StringComparer.Ordinal);
        }

        internal static void SetAll(
            ISet<string> collapsedModuleIds,
            IEnumerable<string> availableModuleIds,
            bool expanded)
        {
            if (collapsedModuleIds == null)
                return;
            foreach (string moduleId in (availableModuleIds ?? Array.Empty<string>())
                         .Where(id => !string.IsNullOrWhiteSpace(id))
                         .Distinct(StringComparer.Ordinal))
            {
                if (expanded)
                    collapsedModuleIds.Remove(moduleId);
                else
                    collapsedModuleIds.Add(moduleId);
            }
        }
    }
}
