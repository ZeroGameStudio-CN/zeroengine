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
        { ShortLabel = shortLabel ?? string.Empty; LongLabel = longLabel ?? string.Empty; Tooltip = tooltip ?? string.Empty; }
        internal string ShortLabel { get; }
        internal string LongLabel { get; }
        internal string Tooltip { get; }
    }

    internal sealed class DashboardViewState
    {
        internal const float DefaultWorkspaceSidebarWidth = 244f;
        internal int Page;
        internal string Search = string.Empty, SelectedPanelFullId = string.Empty;
        internal string[] WorkspaceModuleOrder = Array.Empty<string>(), WorkspacePanelOrder = Array.Empty<string>(), CollapsedWorkspaceModuleIds = Array.Empty<string>();
        internal string[] PinnedPanelIds = Array.Empty<string>(), RecentPanelIds = Array.Empty<string>();
        internal int SidebarScopeFilter;
        internal float WorkspaceSidebarWidth = DefaultWorkspaceSidebarWidth;
        internal Vector2 SystemScroll, WorkspaceNavigationScroll, WorkspaceContentScroll, ContextScroll;
        internal string RouteSourceModuleId = string.Empty, RouteSourcePanelId = string.Empty, RouteSourceSubrouteId = string.Empty, RouteSourceDisplayName = string.Empty;
    }

    internal static class DashboardViewStateStore
    {
        private const string DefaultPrefix = "ZGS.Workbench.";
        private const int CurrentNavigationVersion = 3;
        private static readonly string[] ScrollKeys = { "SystemScroll", "WorkspaceNavigationScroll", "WorkspaceContentScroll", "ContextScroll" };
        private static readonly string[] LegacyAllToolsKeys = { "HomeView", "SelectedCategory", "SelectedScope", "SelectedSafety", "SelectedAvailability", "ShowAdvanced", "ShowMaintenance" };

        internal static DashboardViewState Load(string prefix = DefaultPrefix)
        {
            prefix = string.IsNullOrWhiteSpace(prefix) ? DefaultPrefix : prefix;
            int navVer = EditorPrefs.GetInt(prefix + "NavigationVersion", 0);
            int page = EditorPrefs.GetInt(prefix + "Page", 0);
            if (navVer < 1) page = page == 1 ? 0 : page == 2 ? 1 : page >= 3 ? 2 : page;
            if (navVer < 3 && page >= 2) page = 0;
            return new DashboardViewState
            {
                Page = Mathf.Clamp(page, 0, 1),
                Search = EditorPrefs.GetString(prefix + "Search", string.Empty),
                SelectedPanelFullId = EditorPrefs.GetString(prefix + "SelectedPanel", string.Empty),
                WorkspaceModuleOrder = LoadList(prefix + "WorkspaceModuleOrder"),
                WorkspacePanelOrder = LoadList(prefix + "WorkspacePanelOrder"),
                CollapsedWorkspaceModuleIds = LoadList(prefix + "CollapsedWorkspaceModuleIds"),
                PinnedPanelIds = LoadList(prefix + "PinnedPanelIds"),
                RecentPanelIds = LoadList(prefix + "RecentPanelIds"),
                SidebarScopeFilter = Mathf.Clamp(EditorPrefs.GetInt(prefix + "SidebarScopeFilter", 0), 0, 3),
                WorkspaceSidebarWidth = EditorPrefs.GetFloat(prefix + "WorkspaceSidebarWidth", DashboardViewState.DefaultWorkspaceSidebarWidth),
                SystemScroll = LoadVec(prefix + "SystemScroll"), WorkspaceNavigationScroll = LoadVec(prefix + "WorkspaceNavigationScroll"),
                WorkspaceContentScroll = LoadVec(prefix + "WorkspaceContentScroll"), ContextScroll = LoadVec(prefix + "ContextScroll"),
                RouteSourceModuleId = EditorPrefs.GetString(prefix + "RouteSourceModuleId", string.Empty),
                RouteSourcePanelId = EditorPrefs.GetString(prefix + "RouteSourcePanelId", string.Empty),
                RouteSourceSubrouteId = EditorPrefs.GetString(prefix + "RouteSourceSubrouteId", string.Empty),
                RouteSourceDisplayName = EditorPrefs.GetString(prefix + "RouteSourceDisplayName", string.Empty)
            };
        }

        internal static void Save(DashboardViewState state, string prefix = DefaultPrefix)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            prefix = string.IsNullOrWhiteSpace(prefix) ? DefaultPrefix : prefix;
            EditorPrefs.SetInt(prefix + "NavigationVersion", CurrentNavigationVersion);
            EditorPrefs.SetInt(prefix + "Page", state.Page);
            EditorPrefs.SetString(prefix + "Search", state.Search ?? string.Empty);
            DeleteLegacyKeys(prefix);
            EditorPrefs.SetString(prefix + "SelectedPanel", state.SelectedPanelFullId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourceModuleId", state.RouteSourceModuleId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourcePanelId", state.RouteSourcePanelId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourceSubrouteId", state.RouteSourceSubrouteId ?? string.Empty);
            EditorPrefs.SetString(prefix + "RouteSourceDisplayName", state.RouteSourceDisplayName ?? string.Empty);
            EditorPrefs.SetString(prefix + "WorkspaceModuleOrder", string.Join("\n", state.WorkspaceModuleOrder ?? Array.Empty<string>()));
            EditorPrefs.SetString(prefix + "WorkspacePanelOrder", string.Join("\n", state.WorkspacePanelOrder ?? Array.Empty<string>()));
            EditorPrefs.SetString(prefix + "CollapsedWorkspaceModuleIds", string.Join("\n", state.CollapsedWorkspaceModuleIds ?? Array.Empty<string>()));
            EditorPrefs.SetString(prefix + "PinnedPanelIds", string.Join("\n", state.PinnedPanelIds ?? Array.Empty<string>()));
            EditorPrefs.SetString(prefix + "RecentPanelIds", string.Join("\n", state.RecentPanelIds ?? Array.Empty<string>()));
            EditorPrefs.SetInt(prefix + "SidebarScopeFilter", Mathf.Clamp(state.SidebarScopeFilter, 0, 3));
            EditorPrefs.SetFloat(prefix + "WorkspaceSidebarWidth", state.WorkspaceSidebarWidth);
            SaveVec(prefix + "SystemScroll", state.SystemScroll); SaveVec(prefix + "WorkspaceNavigationScroll", state.WorkspaceNavigationScroll);
            SaveVec(prefix + "WorkspaceContentScroll", state.WorkspaceContentScroll); SaveVec(prefix + "ContextScroll", state.ContextScroll);
        }

        internal static void Delete(string prefix)
        {
            prefix = string.IsNullOrWhiteSpace(prefix) ? DefaultPrefix : prefix;
            foreach (string k in new[] { "NavigationVersion", "Page", "Search", "SelectedPanel", "WorkspaceModuleOrder", "WorkspacePanelOrder", "CollapsedWorkspaceModuleIds", "PinnedPanelIds", "RecentPanelIds", "SidebarScopeFilter", "WorkspaceSidebarWidth", "RouteSourceModuleId", "RouteSourcePanelId", "RouteSourceSubrouteId", "RouteSourceDisplayName" })
                EditorPrefs.DeleteKey(prefix + k);
            DeleteLegacyKeys(prefix);
            foreach (string k in ScrollKeys) { EditorPrefs.DeleteKey(prefix + k + "X"); EditorPrefs.DeleteKey(prefix + k + "Y"); }
        }

        private static void DeleteLegacyKeys(string prefix)
        {
            foreach (string k in LegacyAllToolsKeys) EditorPrefs.DeleteKey(prefix + k);
            foreach (string k in new[] { "ModuleScroll", "ContentScroll" }) { EditorPrefs.DeleteKey(prefix + k + "X"); EditorPrefs.DeleteKey(prefix + k + "Y"); }
        }

        private static Vector2 LoadVec(string k) => new(EditorPrefs.GetFloat(k + "X", 0f), EditorPrefs.GetFloat(k + "Y", 0f));
        private static void SaveVec(string k, Vector2 v) { EditorPrefs.SetFloat(k + "X", v.x); EditorPrefs.SetFloat(k + "Y", v.y); }
        private static string[] LoadList(string k) => EditorPrefs.GetString(k, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
    }

    internal static class DashboardWorkspaceOrder
    {
        internal static string[] Visible(IEnumerable<string> preferred, IEnumerable<string> available)
        {
            var avail = Normalize(available);
            var set = new HashSet<string>(avail, StringComparer.Ordinal);
            return Reconcile(preferred, avail).Where(set.Contains).ToArray();
        }

        internal static string[] Move(IEnumerable<string> preferred, IEnumerable<string> available, string draggedId, string targetId, bool before)
        {
            var avail = Normalize(available);
            var set = new HashSet<string>(avail, StringComparer.Ordinal);
            var order = Reconcile(preferred, avail).ToList();
            if (string.IsNullOrEmpty(draggedId) || string.IsNullOrEmpty(targetId) || draggedId == targetId || !set.Contains(draggedId) || !set.Contains(targetId))
                return order.ToArray();
            order.Remove(draggedId);
            int idx = order.IndexOf(targetId);
            order.Insert(before ? idx : idx + 1, draggedId);
            return order.ToArray();
        }

        private static string[] Reconcile(IEnumerable<string> preferred, IEnumerable<string> available) =>
            Normalize(preferred).Concat(Normalize(available)).Distinct(StringComparer.Ordinal).ToArray();
        private static string[] Normalize(IEnumerable<string> ids) =>
            (ids ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal readonly struct DashboardWorkspacePanelLayout
    {
        internal DashboardWorkspacePanelLayout(Rect handleRect, Rect buttonRect, Rect selectionRect) { HandleRect = handleRect; ButtonRect = buttonRect; SelectionRect = selectionRect; }
        internal Rect HandleRect { get; }
        internal Rect ButtonRect { get; }
        internal Rect SelectionRect { get; }
    }

    internal readonly struct DashboardWorkspaceSplitLayout
    {
        internal DashboardWorkspaceSplitLayout(float sidebarWidth, float contentWidth) { SidebarWidth = sidebarWidth; ContentWidth = contentWidth; }
        internal float SidebarWidth { get; }
        internal float ContentWidth { get; }
    }

    internal static class DashboardWorkspaceLayout
    {
        internal static DashboardWorkspaceSplitLayout CalculateSplitLayout(float windowWidth, float preferredSidebarWidth, float chromeWidth, float sidebarMinWidth, float sidebarMaxWidth, float sidebarMaximumFraction)
        {
            float avail = Mathf.Max(2f, windowWidth - Mathf.Max(0f, chromeWidth));
            float limit = Mathf.Min(Mathf.Max(1f, sidebarMaxWidth), avail * Mathf.Clamp(sidebarMaximumFraction, 0.1f, 0.9f));
            float sidebar = Mathf.Clamp(preferredSidebarWidth, Mathf.Min(Mathf.Max(1f, sidebarMinWidth), limit), limit);
            return new DashboardWorkspaceSplitLayout(sidebar, Mathf.Max(1f, avail - sidebar));
        }

        internal static DashboardWorkspacePanelLayout CalculatePanelLayout(Rect rowRect, float handleInset, float handleWidth, float gap, float rightInset, float verticalInset, float selectionWidth)
        {
            float hi = Mathf.Max(0f, handleInset), hw = Mathf.Max(0f, handleWidth), g = Mathf.Max(0f, gap), ri = Mathf.Max(0f, rightInset);
            float vi = Mathf.Clamp(verticalInset, 0f, Mathf.Max(0f, (rowRect.height - 1f) * 0.5f));
            float btnRight = Mathf.Max(rowRect.x + 1f, rowRect.xMax - ri);
            float btnX = Mathf.Min(rowRect.x + hi + hw + g, btnRight - 1f);
            float handleX = Mathf.Min(rowRect.x + hi, btnX);
            var handle = new Rect(handleX, rowRect.y, Mathf.Min(hw, Mathf.Max(0f, btnX - g - handleX)), rowRect.height);
            var btn = new Rect(btnX, rowRect.y + vi, btnRight - btnX, Mathf.Max(1f, rowRect.height - vi * 2f));
            var sel = new Rect(btn.x, btn.y + 1f, Mathf.Min(Mathf.Max(1f, selectionWidth), btn.width), Mathf.Max(1f, btn.height - 2f));
            return new DashboardWorkspacePanelLayout(handle, btn, sel);
        }
    }

    internal static class DashboardWorkspaceFoldout
    {
        internal static bool IsExpanded(IEnumerable<string> collapsed, string moduleId, bool searchActive) =>
            searchActive || !(collapsed ?? Array.Empty<string>()).Contains(moduleId, StringComparer.Ordinal);
        internal static void SetAll(ISet<string> collapsed, IEnumerable<string> available, bool expanded)
        {
            if (collapsed == null) return;
            foreach (string id in (available ?? Array.Empty<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
                if (expanded) collapsed.Remove(id); else collapsed.Add(id);
        }
    }
}
