using System;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Favorites.Editor
{
    [EditorWorkspacePanelProvider("zeroengine.favorites")]
    public sealed class FavoritesDashboardPanelProvider : IEditorWorkspacePanelProvider
    {
        public IEditorWorkspacePanel CreatePanel(string panelId) =>
            panelId == "favorites" ? new FavoritesDashboardPanel() : null;
    }

    /// <summary>
    /// Native Precision Studio UI Toolkit workspace panel for ZeroEngine Dashboard (ZGS > 工作台),
    /// sharing <see cref="FavoritesWorkspaceView"/> directly with <see cref="FavoritesWindow"/>.
    /// </summary>
    public sealed class FavoritesDashboardPanel : IEditorWorkspaceVisualElementPanel, IEditorWorkspaceFullWidthPanel
    {
        private FavoritesWorkspaceView _workspaceView;

        public float RefreshInterval => 0f;

        public void Activate(EditorWorkspacePanelContext context) { }

        public VisualElement CreateWorkspaceView(EditorWorkspacePanelContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));
            _workspaceView?.Dispose();
            _workspaceView = new FavoritesWorkspaceView(
                isEmbedded: true,
                routeNavigator: context.Owner as IEditorWorkspaceRouteNavigator,
                onPopOutStandalone: () => FavoritesWindow.Open());
            return _workspaceView;
        }

        public void Deactivate()
        {
            _workspaceView?.Dispose();
            _workspaceView = null;
        }

        public void Tick(EditorWorkspacePanelContext context, double timeSinceStartup) { }

        public void OnGUI(EditorWorkspacePanelContext context)
        {
            EditorUiGUILayout.EmptyState("请升级至支持 UI Toolkit 的 ZeroEngine 工作台，或点击 Window > ZeroEngine > Favorites 打开独立收藏窗。");
        }

        public void Dispose() => Deactivate();
    }
}
